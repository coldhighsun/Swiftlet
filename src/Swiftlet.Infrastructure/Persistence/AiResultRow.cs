using Swiftlet.Application.Ai;

namespace Swiftlet.Infrastructure.Persistence;

/// <summary>
/// One stored AI answer about a message, a row of the table <c>AiResults</c> of an account database.
/// </summary>
public sealed class AiResultRow
{
    /// <summary>
    /// Gets or sets the message the answer is about.
    /// </summary>
    public Guid MessageId { get; set; }

    /// <summary>
    /// Gets or sets the task.
    /// </summary>
    public AiMessageTask Task { get; set; }

    /// <summary>
    /// Gets or sets the language of the answer.
    /// </summary>
    public AiLanguage Language { get; set; }

    /// <summary>
    /// Gets or sets the answer as text.
    /// </summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the translated message as HTML, or <see langword="null"/>.
    /// </summary>
    public string? Html { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether only the beginning of the message was sent.
    /// </summary>
    public bool IsInputTruncated { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the answer stopped at the output limit.
    /// </summary>
    public bool IsOutputTruncated { get; set; }

    /// <summary>
    /// Gets or sets how many pieces of an HTML translation stayed in their language.
    /// </summary>
    public int Untranslated { get; set; }

    /// <summary>
    /// Gets or sets when the answer was stored.
    /// </summary>
    public DateTimeOffset CreatedAt { get; set; }
}
