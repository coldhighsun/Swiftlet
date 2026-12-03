using System.Text.Json;
using Swiftlet.Application.Abstractions;

namespace Swiftlet.Application.Sending;

/// <summary>
/// Turns a message being written into the bytes kept in the local draft store, and back.
/// </summary>
public static class LocalDraftSerializer
{
    /// <summary>
    /// The serialized form of a message; attachments are kept as bytes.
    /// </summary>
    /// <param name="To">The To recipients as typed.</param>
    /// <param name="Cc">The Cc recipients as typed.</param>
    /// <param name="Bcc">The Bcc recipients as typed.</param>
    /// <param name="Subject">The subject.</param>
    /// <param name="TextBody">The plain text body.</param>
    /// <param name="HtmlBody">The HTML body, or <see langword="null"/> for a plain text message.</param>
    /// <param name="InReplyTo">The Message-ID being replied to.</param>
    /// <param name="Attachments">The attachments.</param>
    private sealed record Stored(
        string[] To,
        string[] Cc,
        string[] Bcc,
        string Subject,
        string TextBody,
        string? HtmlBody,
        string? InReplyTo,
        StoredAttachment[] Attachments);

    /// <summary>
    /// The serialized form of an attachment.
    /// </summary>
    /// <param name="FileName">The file name.</param>
    /// <param name="ContentType">The content type.</param>
    /// <param name="Content">The bytes.</param>
    private sealed record StoredAttachment(string FileName, string ContentType, byte[] Content);

    /// <summary>
    /// Serializes a message.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <returns>The bytes to store.</returns>
    public static byte[] Serialize(OutgoingMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var stored = new Stored(
            [.. message.To],
            [.. message.Cc],
            [.. message.Bcc],
            message.Subject,
            message.TextBody,
            message.HtmlBody,
            message.InReplyTo,
            [.. message.Attachments.Select(a => new StoredAttachment(a.FileName, a.ContentType, a.Content.ToArray()))]);
        return JsonSerializer.SerializeToUtf8Bytes(stored);
    }

    /// <summary>
    /// Reads a message back.
    /// </summary>
    /// <param name="content">The stored bytes.</param>
    /// <returns>The message.</returns>
    /// <exception cref="JsonException">The bytes are not a stored message.</exception>
    public static OutgoingMessage Deserialize(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var stored = JsonSerializer.Deserialize<Stored>(content) ?? throw new JsonException("The draft is empty.");
        return new OutgoingMessage
        {
            To = stored.To,
            Cc = stored.Cc,
            Bcc = stored.Bcc,
            Subject = stored.Subject,
            TextBody = stored.TextBody,
            HtmlBody = stored.HtmlBody,
            InReplyTo = stored.InReplyTo,
            Attachments = [.. stored.Attachments.Select(a => new OutgoingAttachment(a.FileName, a.ContentType, a.Content))],
        };
    }
}
