using MimeKit;
using MimeKit.Utils;
using Swiftlet.Application.Abstractions;
using Swiftlet.Domain.Accounts;

namespace Swiftlet.Infrastructure.Mail;

/// <summary>
/// Builds MIME messages from user-composed <see cref="OutgoingMessage"/> values.
/// </summary>
internal static class OutgoingMimeBuilder
{
    /// <summary>
    /// Builds the MIME message to send.
    /// </summary>
    /// <param name="account">The sending account.</param>
    /// <param name="outgoing">The composed message.</param>
    /// <param name="draft">
    /// Whether the message is a draft: it may then lack recipients, and addresses that cannot be parsed yet (half typed)
    /// are left out instead of failing.
    /// </param>
    /// <returns>The MIME message.</returns>
    public static MimeMessage Build(MailAccount account, OutgoingMessage outgoing, bool draft = false)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(outgoing);

        if (!draft && outgoing.To.Count + outgoing.Cc.Count + outgoing.Bcc.Count == 0)
        {
            throw new ArgumentException("At least one recipient is required.", nameof(outgoing));
        }

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(account.DisplayName, account.EmailAddress));
        message.To.AddRange(ParseAddresses(outgoing.To, draft));
        message.Cc.AddRange(ParseAddresses(outgoing.Cc, draft));
        message.Bcc.AddRange(ParseAddresses(outgoing.Bcc, draft));
        message.Subject = outgoing.Subject;
        message.MessageId = MimeUtils.GenerateMessageId();
        if (!string.IsNullOrWhiteSpace(outgoing.InReplyTo))
        {
            message.InReplyTo = outgoing.InReplyTo;
            message.References.Add(outgoing.InReplyTo);
        }

        var body = new BodyBuilder { TextBody = outgoing.TextBody, HtmlBody = outgoing.HtmlBody };
        foreach (var attachment in outgoing.Attachments)
        {
            var contentType = string.IsNullOrWhiteSpace(attachment.ContentType)
                || attachment.ContentType == "application/octet-stream"
                ? MimeTypes.GetMimeType(attachment.FileName)
                : attachment.ContentType;
            body.Attachments.Add(attachment.FileName, attachment.Content.ToArray(), ContentType.Parse(contentType));
        }

        message.Body = body.ToMessageBody();
        return message;
    }

    /// <summary>
    /// Parses recipient addresses.
    /// </summary>
    /// <param name="addresses">The addresses as typed.</param>
    /// <param name="lenient">Whether to skip addresses that cannot be parsed instead of throwing.</param>
    /// <returns>The parsed addresses.</returns>
    private static IEnumerable<MailboxAddress> ParseAddresses(IEnumerable<string> addresses, bool lenient)
    {
        foreach (var address in addresses)
        {
            if (!lenient)
            {
                yield return MailboxAddress.Parse(address);
            }
            else if (MailboxAddress.TryParse(address, out var parsed))
            {
                yield return parsed;
            }
        }
    }
}
