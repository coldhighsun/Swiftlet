using Swiftlet.Application.Abstractions;

namespace Swiftlet.Infrastructure.Mail;

/// <summary>
/// An IMAP session that <see cref="PooledImapSessionFactory"/> can lend out again after it was returned.
/// </summary>
internal interface IPoolableImapSession : IImapSession
{
    /// <summary>
    /// Gets a value indicating whether the connection is still open and signed in, as far as it is known without asking the server.
    /// </summary>
    bool IsConnected { get; }

    /// <summary>
    /// Asks the server whether the connection still works and forgets what the previous borrower left behind.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that fails if the connection cannot be used any more.</returns>
    Task PrepareForReuseAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Drops the connection at once, without signing out.
    /// </summary>
    void Abort();
}
