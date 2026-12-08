using Swiftlet.Domain.Accounts;

namespace Swiftlet.Application.Abstractions;

/// <summary>
/// Provides authenticated IMAP connections for accounts.
/// </summary>
public interface IImapSessionFactory
{
    /// <summary>
    /// Gets a signed-in connection to the IMAP server of an account, which may be one that was used before.
    /// </summary>
    /// <param name="account">The account.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The open session; the caller disposes it.</returns>
    Task<IImapSession> ConnectAsync(MailAccount account, CancellationToken cancellationToken = default);

    /// <summary>
    /// Signs in on a new connection that is never shared, for verifying credentials and for waiting for changes.
    /// </summary>
    /// <param name="account">The account.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The open session; disposing it signs out.</returns>
    Task<IImapSession> ConnectDedicatedAsync(MailAccount account, CancellationToken cancellationToken = default);

    /// <summary>
    /// Connects and authenticates with a password that is not stored yet, to verify it before it replaces the stored one.
    /// </summary>
    /// <param name="account">The password account.</param>
    /// <param name="password">The password to sign in with.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The open session; the caller disposes it.</returns>
    Task<IImapSession> ConnectAsync(MailAccount account, string password, CancellationToken cancellationToken = default);
}
