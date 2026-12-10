using AwesomeAssertions;
using Swiftlet.Application.Abstractions;
using Swiftlet.Application.Sync;
using Swiftlet.Domain.Accounts;
using Swiftlet.Infrastructure.Mail;

namespace Swiftlet.Infrastructure.Tests;

/// <summary>
/// Tests for <see cref="PooledImapSessionFactory"/> with fake connections and a virtual clock.
/// </summary>
public class PooledImapSessionFactoryTests
{
    /// <summary>
    /// Verifies a returned connection is checked and lent again.
    /// </summary>
    [Fact]
    public async Task ConnectAsync_AfterReturn_ReusesTheConnection()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var account = TestData.Account("a@example.com");

        await h.BorrowAndReturnAsync(account, ct);
        await h.BorrowAndReturnAsync(account, ct);

        var session = h.Inner.Sessions.Should().ContainSingle().Subject;
        session.HealthChecks.Should().Be(1);
        session.Disposed.Should().BeFalse();
    }

    /// <summary>
    /// Verifies borrowing is not limited while keeping is.
    /// </summary>
    [Fact]
    public async Task ConnectAsync_ConcurrentBorrowers_GetSeparateConnectionsAndOnlyThreeAreKept()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var account = TestData.Account("a@example.com");
        var leases = new List<IImapSession>();
        for (var i = 0; i < 5; i++)
        {
            leases.Add(await h.Pool.ConnectAsync(account, ct));
        }

        foreach (var lease in leases)
        {
            await lease.DisposeAsync();
        }

        h.Inner.Sessions.Should().HaveCount(5);
        h.Inner.Sessions.Count(s => s.Disposed).Should().Be(2);
    }

    /// <summary>
    /// Verifies accounts never share connections.
    /// </summary>
    [Fact]
    public async Task ConnectAsync_OtherAccount_DoesNotShareConnections()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();

        await h.BorrowAndReturnAsync(TestData.Account("a@example.com"), ct);
        await h.BorrowAndReturnAsync(TestData.Account("b@example.com"), ct);

        h.Inner.Sessions.Should().HaveCount(2);
    }

    /// <summary>
    /// Verifies a connection outlives the default sync interval.
    /// </summary>
    [Fact]
    public async Task ConnectAsync_WithinIdleLifetime_Reuses()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var account = TestData.Account("a@example.com");
        await h.BorrowAndReturnAsync(account, ct);

        h.Time.Advance(TimeSpan.FromMinutes(6));
        await h.BorrowAndReturnAsync(account, ct);

        h.Inner.Sessions.Should().ContainSingle();
    }

    /// <summary>
    /// Verifies expired connections are closed by the timer.
    /// </summary>
    [Fact]
    public async Task Sweep_IdleTooLong_ClosesWithoutAnyBorrow()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        await h.BorrowAndReturnAsync(TestData.Account("a@example.com"), ct);

        h.Time.Advance(TimeSpan.FromMinutes(7));

        h.Inner.Sessions[0].Disposed.Should().BeTrue();
    }

    /// <summary>
    /// Verifies old connections are not kept.
    /// </summary>
    [Fact]
    public async Task DisposeAsync_PastMaximumLifetime_ClosesInsteadOfKeeping()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var lease = await h.Pool.ConnectAsync(TestData.Account("a@example.com"), ct);

        h.Time.Advance(TimeSpan.FromMinutes(30));
        await lease.DisposeAsync();

        h.Inner.Sessions[0].Disposed.Should().BeTrue();
    }

    /// <summary>
    /// Verifies a streamed download that completes leaves the connection reusable.
    /// </summary>
    [Fact]
    public async Task StreamNewMessagesAsync_Completes_KeepsTheConnection()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var lease = await h.Pool.ConnectAsync(TestData.Account("a@example.com"), ct);

        var received = new List<uint>();
        await foreach (var message in lease.StreamNewMessagesAsync("INBOX", 0, 10, ct))
        {
            received.Add(message.Uid);
        }
        await lease.DisposeAsync();

        received.Should().Equal(1u, 2u);
        h.Inner.Sessions[0].Disposed.Should().BeFalse();
    }

    /// <summary>
    /// Verifies a streamed download that fails halfway hands over what arrived and then drops the connection.
    /// </summary>
    [Fact]
    public async Task StreamNewMessagesAsync_FailsHalfway_DeliversEarlierMessagesAndClosesTheConnection()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var lease = await h.Pool.ConnectAsync(TestData.Account("a@example.com"), ct);
        h.Inner.Sessions[0].CallError = new IOException("reset");

        var received = new List<uint>();
        var download = async () =>
        {
            await foreach (var message in lease.StreamNewMessagesAsync("INBOX", 0, 10, ct))
            {
                received.Add(message.Uid);
            }
        };
        await download.Should().ThrowAsync<IOException>();
        await lease.DisposeAsync();

        received.Should().Equal(1u);
        h.Inner.Sessions[0].Disposed.Should().BeTrue();
    }

    /// <summary>
    /// Verifies which failures make a connection unusable.
    /// </summary>
    [Theory]
    [InlineData(typeof(IOException), true)]
    [InlineData(typeof(OperationCanceledException), true)]
    [InlineData(typeof(MailOperationRejectedException), false)]
    [InlineData(typeof(NotSupportedException), false)]
    public async Task DisposeAsync_AfterFailedCall_ClosesUnlessTheServerOnlyRefused(Type error, bool closed)
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var lease = await h.Pool.ConnectAsync(TestData.Account("a@example.com"), ct);
        h.Inner.Sessions[0].CallError = error == typeof(MailOperationRejectedException)
            ? new MailOperationRejectedException("no", new IOException())
            : (Exception)Activator.CreateInstance(error)!;

        var call = () => lease.GetUidValidityAsync("INBOX", ct);
        (await call.Should().ThrowAsync<Exception>()).Which.Should().BeOfType(error);
        await lease.DisposeAsync();

        h.Inner.Sessions[0].Disposed.Should().Be(closed);
    }

    /// <summary>
    /// Verifies a connection with a running call is not kept.
    /// </summary>
    [Fact]
    public async Task DisposeAsync_CallStillRunning_ClosesTheConnection()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var lease = await h.Pool.ConnectAsync(TestData.Account("a@example.com"), ct);
        var gate = new TaskCompletionSource<uint>();
        h.Inner.Sessions[0].CallGate = gate.Task;
        var running = lease.GetUidValidityAsync("INBOX", ct);

        await lease.DisposeAsync();
        gate.SetResult(1);
        await running;

        h.Inner.Sessions[0].Disposed.Should().BeTrue();
    }

    /// <summary>
    /// Verifies returning twice does not make a connection available twice.
    /// </summary>
    [Fact]
    public async Task DisposeAsync_Twice_ReturnsOnlyOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var account = TestData.Account("a@example.com");
        var lease = await h.Pool.ConnectAsync(account, ct);

        await lease.DisposeAsync();
        await lease.DisposeAsync();
        await h.Pool.ConnectAsync(account, ct);
        await h.Pool.ConnectAsync(account, ct);

        h.Inner.Sessions.Should().HaveCount(2, "the same connection must not be lent twice");
    }

    /// <summary>
    /// Verifies an old reference cannot reach the connection.
    /// </summary>
    [Fact]
    public async Task Lease_UsedAfterReturn_Throws()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var lease = await h.Pool.ConnectAsync(TestData.Account("a@example.com"), ct);
        await lease.DisposeAsync();

        var call = () => lease.GetUidValidityAsync("INBOX", ct);

        await call.Should().ThrowAsync<ObjectDisposedException>();
    }

    /// <summary>
    /// Verifies waiting for changes needs a dedicated connection.
    /// </summary>
    [Fact]
    public async Task Lease_WaitForChange_IsRefused()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        await using var lease = await h.Pool.ConnectAsync(TestData.Account("a@example.com"), ct);

        var call = () => lease.WaitForInboxChangeAsync("INBOX", TimeSpan.FromMinutes(1), ct);

        await call.Should().ThrowAsync<NotSupportedException>();
    }

    /// <summary>
    /// Verifies a dead connection is replaced.
    /// </summary>
    [Fact]
    public async Task ConnectAsync_UnusedConnectionDropped_OpensANewOne()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var account = TestData.Account("a@example.com");
        await h.BorrowAndReturnAsync(account, ct);
        h.Inner.Sessions[0].HealthCheck = _ => Task.FromException(new IOException("dropped"));

        await h.BorrowAndReturnAsync(account, ct);

        h.Inner.Sessions.Should().HaveCount(2);
        h.Inner.Sessions[0].Disposed.Should().BeTrue();
    }

    /// <summary>
    /// Verifies a silent server costs only one timeout.
    /// </summary>
    [Fact]
    public async Task ConnectAsync_HealthCheckTimesOut_DropsEveryUnusedConnectionOfTheAccount()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var account = TestData.Account("a@example.com");
        var first = await h.Pool.ConnectAsync(account, ct);
        var second = await h.Pool.ConnectAsync(account, ct);
        await first.DisposeAsync();
        await second.DisposeAsync();
        h.Inner.Sessions[1].HealthCheck = token => Task.Delay(Timeout.InfiniteTimeSpan, token);

        var borrow = h.Pool.ConnectAsync(account, ct);
        h.Time.Advance(TimeSpan.FromSeconds(5));
        await borrow;

        h.Inner.Sessions.Should().HaveCount(3);
        h.Inner.Sessions[0].Disposed.Should().BeTrue();
        h.Inner.Sessions[0].HealthChecks.Should().Be(0);
    }

    /// <summary>
    /// Verifies cancellation does not destroy a healthy connection.
    /// </summary>
    [Fact]
    public async Task ConnectAsync_CallerGivesUpDuringHealthCheck_KeepsTheConnection()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var account = TestData.Account("a@example.com");
        await h.BorrowAndReturnAsync(account, ct);
        using var caller = new CancellationTokenSource();
        h.Inner.Sessions[0].HealthCheck = _ => caller.CancelAsync();

        var borrow = () => h.Pool.ConnectAsync(account, caller.Token);
        await borrow.Should().ThrowAsync<OperationCanceledException>();
        h.Inner.Sessions[0].HealthCheck = null;
        await h.BorrowAndReturnAsync(account, ct);

        h.Inner.Sessions.Should().ContainSingle().Which.Disposed.Should().BeFalse();
    }

    /// <summary>
    /// Verifies a changed account gets new connections.
    /// </summary>
    [Fact]
    public async Task Bump_ClosesUnusedConnectionsAndLaterReturns()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var account = TestData.Account("a@example.com");
        var borrowed = await h.Pool.ConnectAsync(account, ct);
        await h.BorrowAndReturnAsync(account, ct);

        h.Revisions.Bump(account.Id);

        h.Inner.Sessions[1].Disposed.Should().BeTrue();
        h.Inner.Sessions[0].Disposed.Should().BeFalse("a borrowed connection is never cut");
        await borrowed.DisposeAsync();
        h.Inner.Sessions[0].Disposed.Should().BeTrue();
    }

    /// <summary>
    /// Verifies a connection is only lent for the server it was opened to.
    /// </summary>
    [Fact]
    public async Task ConnectAsync_ServerEndpointDiffers_DoesNotReuse()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var account = TestData.Account("a@example.com");
        await h.BorrowAndReturnAsync(account, ct);

        account.ChangeServers(new ServerEndpoint("imap.other.example.com", 993, true), account.Smtp);
        await h.BorrowAndReturnAsync(account, ct);

        h.Inner.Sessions.Should().HaveCount(2);
    }

    /// <summary>
    /// Verifies dedicated and password connections are neither taken from nor given to the pool.
    /// </summary>
    [Fact]
    public async Task ConnectDedicatedAndPassword_NeverUseThePool()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var account = TestData.Account("a@example.com");
        await h.BorrowAndReturnAsync(account, ct);

        var dedicated = await h.Pool.ConnectDedicatedAsync(account, ct);
        var withPassword = await h.Pool.ConnectAsync(account, "secret", ct);
        await dedicated.DisposeAsync();
        await withPassword.DisposeAsync();

        h.Inner.Sessions.Should().HaveCount(3);
        dedicated.Should().BeSameAs(h.Inner.Sessions[1]);
        withPassword.Should().BeSameAs(h.Inner.Sessions[2]);
        h.Inner.Sessions[0].HealthChecks.Should().Be(0, "the pooled connection is signed out, never handed over");
    }

    /// <summary>
    /// Verifies a failed dedicated connect leaves no unused connection behind.
    /// </summary>
    [Fact]
    public async Task ConnectDedicatedAsync_Fails_ClosesTheUnusedConnectionsOfTheAccount()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var account = TestData.Account("a@example.com");
        await h.BorrowAndReturnAsync(account, ct);
        h.Inner.Failure = new IOException("too many connections");

        var connect = () => h.Pool.ConnectDedicatedAsync(account, ct);

        await connect.Should().ThrowAsync<IOException>();
        h.Inner.Sessions[0].Disposed.Should().BeTrue();
    }

    /// <summary>
    /// Verifies nothing stays signed in after closing.
    /// </summary>
    [Fact]
    public async Task CloseAsync_ClosesUnusedConnectionsAndLaterReturns()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var account = TestData.Account("a@example.com");
        var borrowed = await h.Pool.ConnectAsync(account, ct);
        await h.BorrowAndReturnAsync(account, ct);

        await h.Pool.CloseAsync();
        await borrowed.DisposeAsync();

        h.Inner.Sessions.Should().OnlyContain(s => s.Disposed);
    }

    /// <summary>
    /// Verifies synchronous disposal only drops the sockets.
    /// </summary>
    [Fact]
    public async Task Dispose_DropsUnusedConnectionsWithoutSigningOut()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        await h.BorrowAndReturnAsync(TestData.Account("a@example.com"), ct);

        h.Pool.Dispose();

        h.Inner.Sessions[0].Aborted.Should().BeTrue();
        h.Inner.Sessions[0].Disposed.Should().BeFalse();
    }

    /// <summary>
    /// Verifies unused connections are signed out before a dedicated one is opened.
    /// </summary>
    [Fact]
    public async Task ConnectDedicatedAsync_UnusedConnections_SignsThemOutFirst()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var account = TestData.Account("a@example.com");
        await h.BorrowAndReturnAsync(account, ct);

        await h.Pool.ConnectDedicatedAsync(account, ct);

        h.Inner.Sessions[0].Disposed.Should().BeTrue();
        h.Inner.Sessions[1].Disposed.Should().BeFalse();
    }

    /// <summary>
    /// Verifies a connect the caller cancelled says nothing about the unused connections.
    /// </summary>
    [Fact]
    public async Task ConnectAsync_NewConnectionCancelled_KeepsUnusedConnections()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var account = TestData.Account("a@example.com");
        var borrowed = await h.Pool.ConnectAsync(account, ct);
        var other = await h.Pool.ConnectAsync(account, ct);
        using var caller = new CancellationTokenSource();
        h.Inner.OnConnect = () =>
        {
            // The borrowed connection comes back while the new one is being opened, then the caller gives up.
            borrowed.DisposeAsync().AsTask().GetAwaiter().GetResult();
            caller.Cancel();
            throw new OperationCanceledException(caller.Token);
        };

        var connect = () => h.Pool.ConnectAsync(account, caller.Token);

        await connect.Should().ThrowAsync<OperationCanceledException>();
        h.Inner.Sessions[0].Disposed.Should().BeFalse();
        await other.DisposeAsync();
    }

    /// <summary>
    /// Verifies closing waits for a sign-out that another path started.
    /// </summary>
    [Fact]
    public async Task CloseAsync_SignOutStillRunning_WaitsForIt()
    {
        var ct = TestContext.Current.CancellationToken;
        using var h = new Harness();
        var account = TestData.Account("a@example.com");
        await h.BorrowAndReturnAsync(account, ct);
        var signOut = new TaskCompletionSource();
        h.Inner.Sessions[0].SignOut = signOut.Task;
        h.Revisions.Bump(account.Id);

        var closing = h.Pool.CloseAsync();

        closing.IsCompleted.Should().BeFalse();
        signOut.SetResult();
        await closing;
    }

    /// <summary>
    /// A pool over fake connections.
    /// </summary>
    private sealed class Harness : IDisposable
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="Harness"/> class.
        /// </summary>
        public Harness()
        {
            Pool = new PooledImapSessionFactory(Inner, Revisions, Time, new CapturingLogger<PooledImapSessionFactory>());
        }

        /// <summary>
        /// Gets the factory opening the fake connections.
        /// </summary>
        public PoolableSessionFactory Inner { get; } = new();

        /// <summary>
        /// Gets the connection settings revisions.
        /// </summary>
        public AccountConnectionRevisions Revisions { get; } = new();

        /// <summary>
        /// Gets the virtual clock.
        /// </summary>
        public VirtualTimeProvider Time { get; } = new();

        /// <summary>
        /// Gets the pool under test.
        /// </summary>
        public PooledImapSessionFactory Pool { get; }

        /// <summary>
        /// Borrows a connection and gives it back.
        /// </summary>
        /// <param name="account">The account.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A task that completes when the connection was returned.</returns>
        public async Task BorrowAndReturnAsync(MailAccount account, CancellationToken cancellationToken)
        {
            await using var lease = await Pool.ConnectAsync(account, cancellationToken);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            Pool.Dispose();
        }
    }

    /// <summary>
    /// Opens a new fake connection every time.
    /// </summary>
    private sealed class PoolableSessionFactory : IImapSessionFactory
    {
        /// <summary>
        /// Gets the connections opened so far.
        /// </summary>
        public List<PoolableSession> Sessions { get; } = [];

        /// <summary>
        /// Gets or sets an exception to throw instead of connecting.
        /// </summary>
        public Exception? Failure { get; set; }

        /// <summary>
        /// Gets or sets something to run instead of opening a connection.
        /// </summary>
        public Action? OnConnect { get; set; }

        /// <inheritdoc />
        public Task<IImapSession> ConnectAsync(MailAccount account, CancellationToken cancellationToken = default)
        {
            OnConnect?.Invoke();
            if (Failure is not null)
            {
                return Task.FromException<IImapSession>(Failure);
            }

            var session = new PoolableSession();
            Sessions.Add(session);
            return Task.FromResult<IImapSession>(session);
        }

        /// <inheritdoc />
        public Task<IImapSession> ConnectAsync(MailAccount account, string password, CancellationToken cancellationToken = default)
        {
            return ConnectAsync(account, cancellationToken);
        }

        /// <inheritdoc />
        public Task<IImapSession> ConnectDedicatedAsync(MailAccount account, CancellationToken cancellationToken = default)
        {
            return ConnectAsync(account, cancellationToken);
        }
    }

    /// <summary>
    /// A fake connection of which only the UIDVALIDITY call does anything.
    /// </summary>
    private sealed class PoolableSession : IPoolableImapSession
    {
        /// <summary>
        /// Gets a value indicating whether the connection was signed out.
        /// </summary>
        public bool Disposed { get; private set; }

        /// <summary>
        /// Gets a value indicating whether the connection was dropped.
        /// </summary>
        public bool Aborted { get; private set; }

        /// <summary>
        /// Gets the number of health checks.
        /// </summary>
        public int HealthChecks { get; private set; }

        /// <summary>
        /// Gets or sets what a health check does; it succeeds when unset.
        /// </summary>
        public Func<CancellationToken, Task>? HealthCheck { get; set; }

        /// <summary>
        /// Gets or sets the error of the next calls.
        /// </summary>
        public Exception? CallError { get; set; }

        /// <summary>
        /// Gets or sets a task the call waits for.
        /// </summary>
        public Task<uint>? CallGate { get; set; }

        /// <inheritdoc />
        public bool IsConnected => !Disposed && !Aborted;

        /// <inheritdoc />
        public bool SupportsIdle => true;

        /// <inheritdoc />
        public async Task PrepareForReuseAsync(CancellationToken cancellationToken)
        {
            HealthChecks++;
            if (HealthCheck is not null)
            {
                await HealthCheck(cancellationToken);
            }
        }

        /// <inheritdoc />
        public void Abort()
        {
            Aborted = true;
        }

        /// <inheritdoc />
        public Task<uint> GetUidValidityAsync(string folderFullName, CancellationToken cancellationToken = default)
        {
            return CallError is not null ? Task.FromException<uint>(CallError) : CallGate ?? Task.FromResult(1u);
        }

        /// <summary>
        /// Gets or sets how long signing out takes; at once when unset.
        /// </summary>
        public Task? SignOut { get; set; }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return SignOut is null ? ValueTask.CompletedTask : new ValueTask(SignOut);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<RemoteFolder>> ListFoldersAsync(CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<RemoteMessage>> FetchNewMessagesAsync(string folderFullName, uint afterUid, int maxCount, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public async IAsyncEnumerable<RemoteMessage> StreamNewMessagesAsync(
            string folderFullName,
            uint afterUid,
            int maxCount,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return TestData.Remote(1);
            if (CallError is not null)
            {
                throw CallError;
            }

            yield return TestData.Remote(2);
        }

        /// <inheritdoc />
        public Task<OlderHeadersPage> ListOlderAsync(string folderFullName, uint beforeUid, int maxCount, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<RemoteMessage>> FetchMessagesAsync(string folderFullName, IReadOnlyList<RemoteHeader> headers, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task<byte[]?> DownloadAttachmentAsync(string folderFullName, uint uid, int ordinal, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task<IReadOnlyDictionary<string, InlineImage>?> DownloadInlineImagesAsync(string folderFullName, uint uid, IReadOnlyCollection<string> contentIds, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task<IReadOnlyDictionary<uint, uint>> DeleteMessagesAsync(string folderFullName, IReadOnlyList<uint> uids, string? destinationFolderFullName, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<uint>> ListUidsBetweenAsync(string folderFullName, uint afterUid, uint beforeUid, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task SetFlagsAsync(string folderFullName, IReadOnlyList<FlagUpdate> updates, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task<RemoteFlagPull> FetchFlagsAsync(string folderFullName, uint minUid, long? sinceModSeq, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task<bool> WaitForInboxChangeAsync(string folderFullName, TimeSpan maxWait, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task<bool> AppendToSentAsync(ReadOnlyMemory<byte> rfc822, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task<DraftReference?> SaveDraftAsync(ReadOnlyMemory<byte> rfc822, DraftReference? previous, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task DiscardDraftAsync(DraftReference draft, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }
}
