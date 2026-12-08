using Microsoft.Extensions.Logging;
using Swiftlet.Application.Abstractions;
using Swiftlet.Application.Sync;
using Swiftlet.Domain.Accounts;

namespace Swiftlet.Infrastructure.Mail;

/// <summary>
/// Keeps signed-in IMAP connections for reuse, so that frequent work does not sign in again and again.
/// A borrower never waits for a connection: without an unused one a new one is opened.
/// </summary>
internal sealed class PooledImapSessionFactory : IImapSessionFactory, IDisposable
{
    /// <summary>
    /// Opens the real connections.
    /// </summary>
    private readonly IImapSessionFactory _inner;

    /// <summary>
    /// Reports changed connection settings, which make the connections of an account unusable.
    /// </summary>
    private readonly AccountConnectionRevisions _revisions;

    /// <summary>
    /// The clock used for every lifetime.
    /// </summary>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// The logger.
    /// </summary>
    private readonly ILogger<PooledImapSessionFactory> _logger;

    /// <summary>
    /// The limits of the pool.
    /// </summary>
    private readonly ImapPoolOptions _options;

    /// <summary>
    /// Guards the unused connections, the running closes and the closed state.
    /// </summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// The unused connections, the most recently returned last.
    /// </summary>
    private readonly List<PooledImapConnection> _idle = [];

    /// <summary>
    /// The sign-outs running in the background.
    /// </summary>
    private readonly HashSet<Task> _closing = [];

    /// <summary>
    /// Closes expired connections.
    /// </summary>
    private readonly ITimer _sweep;

    /// <summary>
    /// Set once the application is shutting down; nothing is kept afterwards.
    /// </summary>
    private bool _closed;

    /// <summary>
    /// Initializes a new instance of the <see cref="PooledImapSessionFactory"/> class.
    /// </summary>
    /// <param name="inner">Opens the real connections.</param>
    /// <param name="revisions">Reports changed connection settings.</param>
    /// <param name="timeProvider">The clock.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="options">The limits; the defaults when omitted.</param>
    public PooledImapSessionFactory(
        IImapSessionFactory inner,
        AccountConnectionRevisions revisions,
        TimeProvider timeProvider,
        ILogger<PooledImapSessionFactory> logger,
        ImapPoolOptions? options = null)
    {
        _inner = inner;
        _revisions = revisions;
        _timeProvider = timeProvider;
        _logger = logger;
        _options = options ?? new ImapPoolOptions();
        _revisions.Changed += OnConnectionChanged;
        _sweep = timeProvider.CreateTimer(_ => CloseExpired(), null, _options.SweepInterval, _options.SweepInterval);
    }

    /// <inheritdoc />
    public async Task<IImapSession> ConnectAsync(MailAccount account, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);

        // Read first: a change while connecting then only costs one needless reconnect.
        var key = PoolKey.For(account, _revisions.Get(account.Id));
        while (Take(key) is { } idle)
        {
            if (await TryPrepareAsync(idle))
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    // The borrower gave up, which says nothing about the connection.
                    await ReturnAsync(idle, true);
                    cancellationToken.ThrowIfCancellationRequested();
                }

                _logger.LogDebug("Reusing an IMAP connection for {Account}", account.EmailAddress);
                return new PooledImapSession(this, idle);
            }

            cancellationToken.ThrowIfCancellationRequested();
        }

        IImapSession session;
        try
        {
            session = await _inner.ConnectAsync(account, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Other unused connections may be what used up the server's connection limit.
            _ = CloseIdle(c => c.Key.AccountId == account.Id, "a new connection failed");
            throw;
        }

        return session is IPoolableImapSession poolable
            ? new PooledImapSession(this, new PooledImapConnection(poolable, key, _timeProvider.GetUtcNow()))
            : session;
    }

    /// <inheritdoc />
    public async Task<IImapSession> ConnectAsync(MailAccount account, string password, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        await ReleaseIdleAsync(account.Id);
        return await _inner.ConnectAsync(account, password, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IImapSession> ConnectDedicatedAsync(MailAccount account, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        await ReleaseIdleAsync(account.Id);
        return await _inner.ConnectDedicatedAsync(account, cancellationToken);
    }

    /// <summary>
    /// Signs out every unused connection and stops keeping them; connections returned later are signed out at once.
    /// </summary>
    /// <returns>A task that completes when every sign-out that has started has ended.</returns>
    public async Task CloseAsync()
    {
        int count;
        lock (_gate)
        {
            _closed = true;
            count = _idle.Count;
        }

        if (count > 0)
        {
            _logger.LogInformation("Closing {Count} unused IMAP connections", count);
        }

        _ = CloseIdle(_ => true, "shutting down");
        Task[] closing;
        lock (_gate)
        {
            closing = [.. _closing];
        }

        await Task.WhenAll(closing);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _revisions.Changed -= OnConnectionChanged;
        _sweep.Dispose();
        List<PooledImapConnection> idle;
        lock (_gate)
        {
            _closed = true;
            idle = [.. _idle];
            _idle.Clear();
        }

        // Synchronous disposal cannot wait for a sign-out, so the sockets are simply dropped.
        foreach (var connection in idle)
        {
            connection.Session.Abort();
        }
    }

    /// <summary>
    /// Takes a connection back from a borrower.
    /// </summary>
    /// <param name="connection">The connection.</param>
    /// <param name="usable">Whether every call of the borrower left it in a known state.</param>
    /// <returns>A task that completes when the connection was kept or signed out.</returns>
    internal async ValueTask ReturnAsync(PooledImapConnection connection, bool usable)
    {
        var now = _timeProvider.GetUtcNow();
        TaskCompletionSource closing;
        lock (_gate)
        {
            // The revision is read under the lock: a change either shows here or closes the connection after it was added.
            if (usable
                && !_closed
                && connection.Session.IsConnected
                && connection.Key.Revision == _revisions.Get(connection.Key.AccountId)
                && now - connection.OpenedAt < _options.MaxLifetime
                && _idle.Count(c => c.Key.AccountId == connection.Key.AccountId) < _options.MaxIdlePerAccount)
            {
                connection.IdleSince = now;
                _idle.Add(connection);
                return;
            }

            closing = TrackClosing();
        }

        _logger.LogDebug("Closing a returned IMAP connection (usable: {Usable})", usable);
        await CloseTrackedAsync(connection.Session, closing);
    }

    /// <summary>
    /// Signs out the unused connections of an account before a connection that does not come from the pool is opened, so
    /// they cannot use up the server's connection limit and make a sign-in check fail.
    /// </summary>
    /// <param name="accountId">The account.</param>
    /// <returns>A task that completes when they are signed out.</returns>
    private Task ReleaseIdleAsync(Guid accountId)
    {
        return CloseIdle(c => c.Key.AccountId == accountId, "a dedicated connection is needed");
    }

    /// <summary>
    /// Removes the most recently used connection that fits, closing the expired and outdated ones on the way.
    /// </summary>
    /// <param name="key">What the borrower needs.</param>
    /// <returns>The connection, or <see langword="null"/> if there is none.</returns>
    private PooledImapConnection? Take(PoolKey key)
    {
        _ = CloseIdle(c => IsExpired(c) || (c.Key.AccountId == key.AccountId && c.Key.Revision < key.Revision), "expired or outdated");
        lock (_gate)
        {
            var index = _idle.FindLastIndex(c => c.Key == key);
            if (index < 0)
            {
                return null;
            }

            var connection = _idle[index];
            _idle.RemoveAt(index);
            return connection;
        }
    }

    /// <summary>
    /// Checks that an unused connection still works, and closes it if not. The check has its own time limit and ignores the
    /// borrower's cancellation, which would otherwise destroy a healthy connection.
    /// </summary>
    /// <param name="connection">The connection, already removed from the unused ones.</param>
    /// <returns><see langword="true"/> if it can be lent out.</returns>
    private async Task<bool> TryPrepareAsync(PooledImapConnection connection)
    {
        if (!connection.Session.IsConnected)
        {
            _ = CloseRemovedAsync(connection);
            return false;
        }

        using var timeout = new CancellationTokenSource(_options.HealthCheckTimeout, _timeProvider);
        try
        {
            await connection.Session.PrepareForReuseAsync(timeout.Token);
            return true;
        }
        catch (Exception ex)
        {
            // Whatever the error, the connection is not usable and a new one can be opened instead.
            _logger.LogDebug(ex, "An unused IMAP connection no longer works");
            _ = CloseRemovedAsync(connection);
            if (timeout.IsCancellationRequested)
            {
                // No answer at all (sleep, lost network): the others are most likely dead too and must not each cost a timeout.
                _ = CloseIdle(c => c.Key.AccountId == connection.Key.AccountId, "the server did not answer");
            }

            return false;
        }
    }

    /// <summary>
    /// Signs out a connection that was already removed from the unused ones.
    /// </summary>
    /// <param name="connection">The connection.</param>
    /// <returns>A task that never fails and need not be awaited.</returns>
    private Task CloseRemovedAsync(PooledImapConnection connection)
    {
        TaskCompletionSource closing;
        lock (_gate)
        {
            closing = TrackClosing();
        }

        return CloseTrackedAsync(connection.Session, closing);
    }

    /// <summary>
    /// Determines whether an unused connection has to be replaced.
    /// </summary>
    /// <param name="connection">The connection.</param>
    /// <returns><see langword="true"/> if it was unused or open for too long.</returns>
    private bool IsExpired(PooledImapConnection connection)
    {
        var now = _timeProvider.GetUtcNow();
        return now - connection.IdleSince >= _options.IdleLifetime || now - connection.OpenedAt >= _options.MaxLifetime;
    }

    /// <summary>
    /// Closes the expired connections; called by the timer.
    /// </summary>
    private void CloseExpired()
    {
        _ = CloseIdle(IsExpired, "expired");
    }

    /// <summary>
    /// Closes the unused connections of an account whose connection settings changed.
    /// </summary>
    /// <param name="sender">The sender.</param>
    /// <param name="e">Names the account.</param>
    private void OnConnectionChanged(object? sender, AccountConnectionChangedEventArgs e)
    {
        _ = CloseIdle(c => c.Key.AccountId == e.AccountId, "the account changed");
    }

    /// <summary>
    /// Removes the unused connections that match and signs them out.
    /// </summary>
    /// <param name="match">Selects the connections.</param>
    /// <param name="reason">Why, for the log.</param>
    /// <returns>A task that completes when they are signed out; it never fails and need not be awaited.</returns>
    private Task CloseIdle(Predicate<PooledImapConnection> match, string reason)
    {
        List<(PooledImapConnection Connection, TaskCompletionSource Closing)> removed;
        lock (_gate)
        {
            // Tracked while still locked, so that CloseAsync never misses a sign-out in between.
            removed = [.. _idle.FindAll(match).Select(c => (c, TrackClosing()))];
            _idle.RemoveAll(c => removed.Exists(r => r.Connection == c));
        }

        if (removed.Count == 0)
        {
            return Task.CompletedTask;
        }

        _logger.LogDebug("Closing {Count} unused IMAP connections: {Reason}", removed.Count, reason);
        return Task.WhenAll(removed.Select(r => CloseTrackedAsync(r.Connection.Session, r.Closing)));
    }

    /// <summary>
    /// Registers a sign-out that is about to start; called while locked.
    /// </summary>
    /// <returns>Completed by <see cref="CloseTrackedAsync"/>.</returns>
    private TaskCompletionSource TrackClosing()
    {
        var closing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _closing.Add(closing.Task);
        return closing;
    }

    /// <summary>
    /// Signs a connection out; a failure is only logged because the connection is being thrown away.
    /// </summary>
    /// <param name="session">The session.</param>
    /// <param name="closing">The registration of this sign-out.</param>
    /// <returns>A task that never fails.</returns>
    private async Task CloseTrackedAsync(IPoolableImapSession session, TaskCompletionSource closing)
    {
        try
        {
            // Not back to the caller's context: at exit the UI thread no longer runs continuations.
            await session.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Nothing depends on the sign-out, and it often runs where nobody could handle the error.
            _logger.LogDebug(ex, "Closing an IMAP connection failed");
        }
        finally
        {
            lock (_gate)
            {
                _closing.Remove(closing.Task);
            }

            closing.SetResult();
        }
    }
}

/// <summary>
/// What a connection was opened with; only a borrower asking for exactly this gets it.
/// </summary>
/// <param name="AccountId">The account.</param>
/// <param name="Revision">The connection settings revision.</param>
/// <param name="Server">The IMAP server.</param>
/// <param name="AuthMethod">The sign-in method.</param>
/// <param name="EmailAddress">The user name.</param>
internal sealed record PoolKey(Guid AccountId, int Revision, ServerEndpoint Server, AuthMethod AuthMethod, string EmailAddress)
{
    /// <summary>
    /// Builds the key of an account.
    /// </summary>
    /// <param name="account">The account.</param>
    /// <param name="revision">Its connection settings revision.</param>
    /// <returns>The key.</returns>
    public static PoolKey For(MailAccount account, int revision)
    {
        return new PoolKey(account.Id, revision, account.Imap, account.AuthMethod, account.EmailAddress);
    }
}

/// <summary>
/// A connection the pool manages.
/// </summary>
/// <param name="session">The session.</param>
/// <param name="key">What it was opened with.</param>
/// <param name="openedAt">When it was opened.</param>
internal sealed class PooledImapConnection(IPoolableImapSession session, PoolKey key, DateTimeOffset openedAt)
{
    /// <summary>
    /// Gets the session.
    /// </summary>
    public IPoolableImapSession Session { get; } = session;

    /// <summary>
    /// Gets what the connection was opened with.
    /// </summary>
    public PoolKey Key { get; } = key;

    /// <summary>
    /// Gets when the connection was opened.
    /// </summary>
    public DateTimeOffset OpenedAt { get; } = openedAt;

    /// <summary>
    /// Gets or sets when the connection was last returned.
    /// </summary>
    public DateTimeOffset IdleSince { get; set; } = openedAt;
}
