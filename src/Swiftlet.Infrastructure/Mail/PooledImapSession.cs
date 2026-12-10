using System.Runtime.CompilerServices;
using Swiftlet.Application.Abstractions;

namespace Swiftlet.Infrastructure.Mail;

/// <summary>
/// One loan of a pooled connection. Disposing it gives the connection back to the pool, which keeps it only if every call
/// left it in a usable state.
/// </summary>
/// <param name="pool">The pool the connection belongs to.</param>
/// <param name="connection">The pooled connection.</param>
internal sealed class PooledImapSession(PooledImapSessionFactory pool, PooledImapConnection connection) : IImapSession
{
    /// <summary>
    /// The number of calls still running.
    /// </summary>
    private int _running;

    /// <summary>
    /// Set once the loan ended.
    /// </summary>
    private int _returned;

    /// <summary>
    /// Set once a call failed in a way that leaves the connection in an unknown state.
    /// </summary>
    private volatile bool _faulted;

    /// <inheritdoc />
    public bool SupportsIdle => Session.SupportsIdle;

    /// <summary>
    /// Gets the underlying session while the loan lasts.
    /// </summary>
    private IPoolableImapSession Session
    {
        get
        {
            // The connection may already be lent to someone else, so an old reference must not reach it.
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _returned) != 0, this);
            return connection.Session;
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<RemoteFolder>> ListFoldersAsync(CancellationToken cancellationToken = default)
    {
        return RunAsync(s => s.ListFoldersAsync(cancellationToken));
    }

    /// <inheritdoc />
    public Task<uint> GetUidValidityAsync(string folderFullName, CancellationToken cancellationToken = default)
    {
        return RunAsync(s => s.GetUidValidityAsync(folderFullName, cancellationToken));
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<RemoteMessage>> FetchNewMessagesAsync(
        string folderFullName,
        uint afterUid,
        int maxCount,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(s => s.FetchNewMessagesAsync(folderFullName, afterUid, maxCount, cancellationToken));
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<RemoteMessage> StreamNewMessagesAsync(
        string folderFullName,
        uint afterUid,
        int maxCount,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // The connection counts as busy for the whole enumeration, so a loan ended too early is not returned to the pool.
        var session = Session;
        Interlocked.Increment(ref _running);
        var enumerator = session.StreamNewMessagesAsync(folderFullName, afterUid, maxCount, cancellationToken)
            .GetAsyncEnumerator(cancellationToken);
        try
        {
            while (true)
            {
                bool hasNext;
                try
                {
                    hasNext = await enumerator.MoveNextAsync();
                }
                catch (Exception ex)
                {
                    MarkFaulted(ex);
                    throw;
                }

                if (!hasNext)
                {
                    yield break;
                }

                yield return enumerator.Current;
            }
        }
        finally
        {
            await enumerator.DisposeAsync();
            Interlocked.Decrement(ref _running);
        }
    }

    /// <inheritdoc />
    public Task<OlderHeadersPage> ListOlderAsync(
        string folderFullName,
        uint beforeUid,
        int maxCount,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(s => s.ListOlderAsync(folderFullName, beforeUid, maxCount, cancellationToken));
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<RemoteMessage>> FetchMessagesAsync(
        string folderFullName,
        IReadOnlyList<RemoteHeader> headers,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(s => s.FetchMessagesAsync(folderFullName, headers, cancellationToken));
    }

    /// <inheritdoc />
    public Task<byte[]?> DownloadAttachmentAsync(
        string folderFullName,
        uint uid,
        int ordinal,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(s => s.DownloadAttachmentAsync(folderFullName, uid, ordinal, cancellationToken));
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<string, InlineImage>?> DownloadInlineImagesAsync(
        string folderFullName,
        uint uid,
        IReadOnlyCollection<string> contentIds,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(s => s.DownloadInlineImagesAsync(folderFullName, uid, contentIds, cancellationToken));
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<uint, uint>> DeleteMessagesAsync(
        string folderFullName,
        IReadOnlyList<uint> uids,
        string? destinationFolderFullName,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(s => s.DeleteMessagesAsync(folderFullName, uids, destinationFolderFullName, cancellationToken));
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<uint>> ListUidsBetweenAsync(
        string folderFullName,
        uint afterUid,
        uint beforeUid,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(s => s.ListUidsBetweenAsync(folderFullName, afterUid, beforeUid, cancellationToken));
    }

    /// <inheritdoc />
    public Task SetFlagsAsync(
        string folderFullName,
        IReadOnlyList<FlagUpdate> updates,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(async s =>
        {
            await s.SetFlagsAsync(folderFullName, updates, cancellationToken);
            return true;
        });
    }

    /// <inheritdoc />
    public Task<RemoteFlagPull> FetchFlagsAsync(
        string folderFullName,
        uint minUid,
        long? sinceModSeq,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(s => s.FetchFlagsAsync(folderFullName, minUid, sinceModSeq, cancellationToken));
    }

    /// <inheritdoc />
    public Task<bool> WaitForInboxChangeAsync(
        string folderFullName,
        TimeSpan maxWait,
        CancellationToken cancellationToken = default)
    {
        // Waiting keeps state between calls that belongs to one watcher, so it needs a dedicated connection.
        throw new NotSupportedException("A pooled connection cannot wait for changes; open a dedicated one.");
    }

    /// <inheritdoc />
    public Task<bool> AppendToSentAsync(ReadOnlyMemory<byte> rfc822, CancellationToken cancellationToken = default)
    {
        return RunAsync(s => s.AppendToSentAsync(rfc822, cancellationToken));
    }

    /// <inheritdoc />
    public Task<DraftReference?> SaveDraftAsync(
        ReadOnlyMemory<byte> rfc822,
        DraftReference? previous,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(s => s.SaveDraftAsync(rfc822, previous, cancellationToken));
    }

    /// <inheritdoc />
    public Task DiscardDraftAsync(DraftReference draft, CancellationToken cancellationToken = default)
    {
        return RunAsync(async s =>
        {
            await s.DiscardDraftAsync(draft, cancellationToken);
            return true;
        });
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _returned, 1) != 0)
        {
            return;
        }

        await pool.ReturnAsync(connection, !_faulted && Volatile.Read(ref _running) == 0);
    }

    /// <summary>
    /// Runs one call on the connection and remembers whether the connection can still be trusted afterwards.
    /// </summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="call">The call.</param>
    /// <returns>The result of the call.</returns>
    private async Task<T> RunAsync<T>(Func<IPoolableImapSession, Task<T>> call)
    {
        var session = Session;
        Interlocked.Increment(ref _running);
        try
        {
            return await call(session);
        }
        catch (Exception ex)
        {
            MarkFaulted(ex);
            throw;
        }
        finally
        {
            Interlocked.Decrement(ref _running);
        }
    }

    /// <summary>
    /// Remembers that a call failed in a way that leaves the connection in an unknown state.
    /// </summary>
    /// <param name="ex">The failure.</param>
    private void MarkFaulted(Exception ex)
    {
        // A refusal is a complete answer of the server. Anything else, cancellation included, may leave a half-read
        // response or a closed socket behind.
        if (ex is not (MailOperationRejectedException or NotSupportedException))
        {
            _faulted = true;
        }
    }
}
