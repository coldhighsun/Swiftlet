namespace Swiftlet.Domain.Drafts;

/// <summary>
/// A draft kept in the local store, for an account whose server has no Drafts folder.
/// </summary>
public sealed class LocalDraft
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LocalDraft"/> class for the persistence layer.
    /// </summary>
    private LocalDraft()
    {
        Subject = string.Empty;
        Recipients = string.Empty;
        Preview = string.Empty;
        Content = [];
    }

    /// <summary>
    /// Gets the identifier.
    /// </summary>
    public Guid Id { get; private set; }

    /// <summary>
    /// Gets the account the message is written from.
    /// </summary>
    public Guid AccountId { get; private set; }

    /// <summary>
    /// Gets the subject, for the list.
    /// </summary>
    public string Subject { get; private set; }

    /// <summary>
    /// Gets the recipients as typed, for the list.
    /// </summary>
    public string Recipients { get; private set; }

    /// <summary>
    /// Gets the start of the text, for the list.
    /// </summary>
    public string Preview { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the message has attachments, for the list.
    /// </summary>
    public bool HasAttachments { get; private set; }

    /// <summary>
    /// Gets when the draft was last saved.
    /// </summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>
    /// Gets the serialized message, attachments included.
    /// </summary>
    public byte[] Content { get; private set; }

    /// <summary>
    /// Creates a draft.
    /// </summary>
    /// <param name="id">The identifier.</param>
    /// <param name="accountId">The account.</param>
    /// <param name="subject">The subject.</param>
    /// <param name="recipients">The recipients as typed.</param>
    /// <param name="updatedAt">When it was saved.</param>
    /// <param name="content">The serialized message.</param>
    /// <param name="preview">The start of the text.</param>
    /// <param name="hasAttachments">Whether the message has attachments.</param>
    /// <returns>The draft.</returns>
    public static LocalDraft Create(
        Guid id,
        Guid accountId,
        string subject,
        string recipients,
        DateTimeOffset updatedAt,
        byte[] content,
        string preview = "",
        bool hasAttachments = false)
    {
        ArgumentNullException.ThrowIfNull(content);
        return new LocalDraft
        {
            Id = id,
            AccountId = accountId,
            Subject = subject ?? string.Empty,
            Recipients = recipients ?? string.Empty,
            UpdatedAt = updatedAt,
            Preview = preview ?? string.Empty,
            HasAttachments = hasAttachments,
            Content = content,
        };
    }
}

/// <summary>
/// What the list of local drafts shows; the content is not loaded.
/// </summary>
/// <param name="Id">The identifier.</param>
/// <param name="AccountId">The account.</param>
/// <param name="Subject">The subject.</param>
/// <param name="Recipients">The recipients as typed.</param>
/// <param name="UpdatedAt">When the draft was last saved.</param>
/// <param name="Preview">The start of the text.</param>
/// <param name="HasAttachments">Whether the message has attachments.</param>
public sealed record LocalDraftSummary(
    Guid Id,
    Guid AccountId,
    string Subject,
    string Recipients,
    DateTimeOffset UpdatedAt,
    string Preview = "",
    bool HasAttachments = false);
