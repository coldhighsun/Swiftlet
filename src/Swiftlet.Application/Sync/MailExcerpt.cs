using System.Text;

namespace Swiftlet.Application.Sync;

/// <summary>
/// Builds the longer, multi-line text excerpt that the new mail pop-up shows like a page of the message.
/// </summary>
public static class MailExcerpt
{
    /// <summary>
    /// The maximum number of characters of an excerpt.
    /// </summary>
    public const int MaxLength = 600;

    /// <summary>
    /// The maximum number of lines of an excerpt.
    /// </summary>
    public const int MaxLines = 6;

    /// <summary>
    /// The maximum number of characters of the body that are looked at, so a huge body costs no more than a small one.
    /// </summary>
    private const int MaxInputLength = 8192;

    /// <summary>
    /// Pictures smaller than this many bytes count as decoration of the message, not as attachments.
    /// </summary>
    private const long MaxDecorativeImageSize = 20 * 1024;

    /// <summary>
    /// Takes the beginning of a plain-text body: line breaks stay, spaces inside a line collapse, runs of blank lines
    /// become a single blank line, and the result is cut at <see cref="MaxLength"/> characters or <see cref="MaxLines"/> lines.
    /// </summary>
    /// <param name="text">The plain-text body; may be <see langword="null"/>.</param>
    /// <returns>The excerpt, or an empty string when there is no text.</returns>
    public static string Build(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        // Only the beginning matters, so a huge body costs no more than a small one.
        text = Truncate(text, MaxInputLength);
        var builder = new StringBuilder();
        var lines = 0;
        var previousBlank = true;
        foreach (var rawLine in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = CollapseSpaces(rawLine);
            if (line.Length == 0)
            {
                // Leading blank lines are dropped and later runs shrink to one.
                if (previousBlank)
                {
                    continue;
                }

                previousBlank = true;
                builder.Append('\n');
                lines++;
            }
            else
            {
                previousBlank = false;
                builder.Append(line).Append('\n');
                lines++;
            }

            if (lines >= MaxLines || builder.Length >= MaxLength)
            {
                break;
            }
        }

        return Truncate(builder.ToString().TrimEnd(), MaxLength).TrimEnd();
    }

    /// <summary>
    /// Lists the file names of attachments worth naming in a notification: small pictures, such as the logos and
    /// banners of a signature, are left out, because they are not what the sender attached.
    /// </summary>
    /// <param name="attachments">The attachments with file name, content type and size in bytes.</param>
    /// <returns>The file names.</returns>
    public static IReadOnlyList<string> AttachmentNames(IEnumerable<(string FileName, string ContentType, long Size)> attachments)
    {
        ArgumentNullException.ThrowIfNull(attachments);
        return
        [
            .. attachments
                .Where(a => !(a.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) && a.Size < MaxDecorativeImageSize))
                .Select(a => a.FileName),
        ];
    }

    /// <summary>
    /// Cuts a text to at most a number of characters without leaving half of a surrogate pair at the end.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="length">The maximum number of characters.</param>
    /// <returns>The text, cut if it was longer.</returns>
    private static string Truncate(string text, int length)
    {
        if (text.Length <= length)
        {
            return text;
        }

        // The character before the cut is a high surrogate whose partner would be cut off.
        return char.IsHighSurrogate(text[length - 1]) ? text[..(length - 1)] : text[..length];
    }

    /// <summary>
    /// Replaces every run of white space inside a line by one space and trims the line.
    /// </summary>
    /// <param name="line">The line, without a line break.</param>
    /// <returns>The collapsed line.</returns>
    private static string CollapseSpaces(string line)
    {
        var builder = new StringBuilder(line.Length);
        var previousWasSpace = false;
        foreach (var ch in line)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!previousWasSpace && builder.Length > 0)
                {
                    builder.Append(' ');
                }

                previousWasSpace = true;
            }
            else
            {
                builder.Append(ch);
                previousWasSpace = false;
            }
        }

        return builder.ToString().TrimEnd();
    }
}
