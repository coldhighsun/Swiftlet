using Swiftlet.Domain.Accounts;

namespace Swiftlet.Application.Abstractions;

/// <summary>
/// Sends messages through the SMTP server of an account.
/// </summary>
public interface IMailSender
{
    /// <summary>
    /// Sends a message.
    /// </summary>
    /// <param name="account">The sending account.</param>
    /// <param name="message">The message to send.</param>
    /// <param name="saveToSent">Whether to append a copy to the Sent folder over IMAP after sending.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the message has been accepted by the server.</returns>
    Task SendAsync(
        MailAccount account,
        OutgoingMessage message,
        bool saveToSent,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves a message being written as a draft in the Drafts folder of the account, replacing an earlier version.
    /// Nothing is sent.
    /// </summary>
    /// <param name="account">The account.</param>
    /// <param name="message">The message as written so far; it may lack recipients.</param>
    /// <param name="previous">The draft saved before, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The reference to the stored draft, or <see langword="null"/> if the server has no Drafts folder.</returns>
    Task<DraftReference?> SaveDraftAsync(
        MailAccount account,
        OutgoingMessage message,
        DraftReference? previous,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a saved draft from the server.
    /// </summary>
    /// <param name="account">The account.</param>
    /// <param name="draft">The draft to delete.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the draft has been removed.</returns>
    Task DiscardDraftAsync(MailAccount account, DraftReference draft, CancellationToken cancellationToken = default);
}
