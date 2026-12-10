namespace Swiftlet.Domain.Messages;

/// <summary>
/// What a message list needs of a message: everything except the HTML body, which is large and only read when a message is
/// opened. Persistence fills it from a projection and turns it into a <see cref="MailMessage"/> with
/// <see cref="MailMessage.FromListRow"/>.
/// </summary>
public sealed class MessageListRow
{
    /// <summary>
    /// Gets the unique identifier of the message.
    /// </summary>
    public required Guid Id { get; init; }

    /// <summary>
    /// Gets the identifier of the owning account.
    /// </summary>
    public required Guid AccountId { get; init; }

    /// <summary>
    /// Gets the identifier of the folder containing the message.
    /// </summary>
    public required Guid FolderId { get; init; }

    /// <summary>
    /// Gets the IMAP UID of the message within its folder.
    /// </summary>
    public required uint Uid { get; init; }

    /// <summary>
    /// Gets the Message-ID header value, if present.
    /// </summary>
    public string? MessageIdHeader { get; init; }

    /// <summary>
    /// Gets the subject.
    /// </summary>
    public required string Subject { get; init; }

    /// <summary>
    /// Gets the sender's display name.
    /// </summary>
    public required string FromName { get; init; }

    /// <summary>
    /// Gets the sender's address.
    /// </summary>
    public required string FromAddress { get; init; }

    /// <summary>
    /// Gets the recipients as a comma-separated list of addresses.
    /// </summary>
    public required string Recipients { get; init; }

    /// <summary>
    /// Gets the time the message was sent.
    /// </summary>
    public required DateTimeOffset SentAt { get; init; }

    /// <summary>
    /// Gets the plain-text body.
    /// </summary>
    public required string BodyText { get; init; }

    /// <summary>
    /// Gets the one-line preview.
    /// </summary>
    public required string Preview { get; init; }

    /// <summary>
    /// Gets a value indicating whether the message has been read.
    /// </summary>
    public required bool IsRead { get; init; }

    /// <summary>
    /// Gets a value indicating whether the message is starred.
    /// </summary>
    public required bool IsFlagged { get; init; }

    /// <summary>
    /// Gets a value indicating whether a local flag change waits to be written to the server.
    /// </summary>
    public required bool IsFlagSyncPending { get; init; }

    /// <summary>
    /// Gets a value indicating whether the message is hidden because it is being deleted or moved.
    /// </summary>
    public required bool IsDeletePending { get; init; }

    /// <summary>
    /// Gets the folder the message is being moved to, if any.
    /// </summary>
    public Guid? PendingMoveFolderId { get; init; }

    /// <summary>
    /// Gets a value indicating whether the message has an HTML body, which this row does not carry.
    /// </summary>
    public required bool HasHtml { get; init; }

    /// <summary>
    /// Gets the attachment metadata.
    /// </summary>
    public required List<MailAttachment> Attachments { get; init; }
}
