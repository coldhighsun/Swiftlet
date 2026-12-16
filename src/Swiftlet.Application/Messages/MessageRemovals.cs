namespace Swiftlet.Application.Messages;

/// <summary>
/// Tells work that depends on a cached message, such as an AI request, that the message was deleted, so it can stop at
/// once. Moving a message elsewhere is not a removal; moving it to Trash is.
/// </summary>
public interface IMessageRemovals
{
    /// <summary>
    /// Starts watching a message. Dispose the lease when the work ended.
    /// </summary>
    /// <param name="messageId">The message.</param>
    /// <returns>A lease whose token is cancelled when the message is removed.</returns>
    MessageRemovalLease Watch(Guid messageId);

    /// <summary>
    /// Reports that messages were removed; everything watching one of them is cancelled.
    /// </summary>
    /// <param name="messageIds">The removed messages.</param>
    void Report(IEnumerable<Guid> messageIds);
}

/// <summary>
/// A watch on one message, released when disposed.
/// </summary>
public sealed class MessageRemovalLease : IDisposable
{
    /// <summary>
    /// The action that releases the watch.
    /// </summary>
    private readonly Action _release;

    /// <summary>
    /// Initializes a new instance of the <see cref="MessageRemovalLease"/> class.
    /// </summary>
    /// <param name="release">Releases the watch.</param>
    /// <param name="token">The token cancelled when the message is removed.</param>
    public MessageRemovalLease(Action release, CancellationToken token)
    {
        Token = token;
        _release = release;
    }

    /// <summary>
    /// Gets the token cancelled when the message is removed.
    /// </summary>
    public CancellationToken Token { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        _release();
    }
}

/// <summary>
/// Thrown, in place of a cancellation by the caller, when the message a request is about was removed meanwhile.
/// </summary>
public sealed class MessageRemovedException : OperationCanceledException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MessageRemovedException"/> class.
    /// </summary>
    public MessageRemovedException()
        : base("The message was removed.")
    {
    }
}

/// <summary>
/// The in-memory <see cref="IMessageRemovals"/>.
/// </summary>
public sealed class MessageRemovals : IMessageRemovals
{
    /// <summary>
    /// Guards <see cref="_watches"/>.
    /// </summary>
    private readonly object _gate = new();

    /// <summary>
    /// The watched messages.
    /// </summary>
    private readonly Dictionary<Guid, Watched> _watches = [];

    /// <summary>
    /// Gets how many messages are watched, so tests can check that nothing leaks.
    /// </summary>
    public int WatchedCount
    {
        get
        {
            lock (_gate)
            {
                return _watches.Count;
            }
        }
    }

    /// <inheritdoc />
    public MessageRemovalLease Watch(Guid messageId)
    {
        Watched watched;
        lock (_gate)
        {
            if (!_watches.TryGetValue(messageId, out watched!))
            {
                watched = new Watched();
                _watches[messageId] = watched;
            }

            watched.Count++;
        }

        return new MessageRemovalLease(() => Release(messageId, watched), watched.Source.Token);
    }

    /// <inheritdoc />
    public void Report(IEnumerable<Guid> messageIds)
    {
        ArgumentNullException.ThrowIfNull(messageIds);
        List<Watched> hit = [];
        lock (_gate)
        {
            foreach (var id in messageIds)
            {
                if (_watches.Remove(id, out var watched))
                {
                    hit.Add(watched);
                }
            }
        }

        // Outside the lock: cancelling runs the continuations of the waiting requests.
        foreach (var watched in hit)
        {
            try
            {
                watched.Source.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The last lease was released between taking the watch out and cancelling it: nobody waits any more.
            }
        }
    }

    /// <summary>
    /// Releases one lease.
    /// </summary>
    /// <param name="messageId">The message.</param>
    /// <param name="watched">The watch the lease belongs to.</param>
    private void Release(Guid messageId, Watched watched)
    {
        var dispose = false;
        lock (_gate)
        {
            watched.Count--;
            if (watched.Count == 0)
            {
                dispose = true;
                if (_watches.TryGetValue(messageId, out var current) && ReferenceEquals(current, watched))
                {
                    _watches.Remove(messageId);
                }
            }
        }

        if (dispose)
        {
            watched.Source.Dispose();
        }
    }

    /// <summary>
    /// One watched message.
    /// </summary>
    private sealed class Watched
    {
        /// <summary>
        /// Gets the source cancelled on removal.
        /// </summary>
        public CancellationTokenSource Source { get; } = new();

        /// <summary>
        /// Gets or sets how many leases hold the watch.
        /// </summary>
        public int Count { get; set; }
    }
}
