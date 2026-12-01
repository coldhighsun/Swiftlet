using System.Text;
using System.Text.RegularExpressions;

namespace Swiftlet.Application.Ai;

/// <summary>
/// Removes what only costs tokens from a mail body before it is sent to an AI service: invisible padding characters
/// and the quoted earlier messages of a reply chain.
/// </summary>
public static partial class AiBodyCleaner
{
    /// <summary>
    /// Cleans a body. The result is never empty when the input has visible text: a body that consists only of
    /// quotes is returned with just its invisible characters removed.
    /// </summary>
    /// <param name="body">The body with <c>\n</c> line endings.</param>
    /// <param name="isForward">Whether the message is a forward, whose content below a marker must be kept.</param>
    /// <returns>The cleaned body.</returns>
    public static string Clean(string body, bool isForward = false)
    {
        ArgumentNullException.ThrowIfNull(body);
        var visible = RemoveInvisible(body);
        var withoutQuotes = RemoveQuotes(visible, isForward);
        return string.IsNullOrWhiteSpace(withoutQuotes) ? visible : withoutQuotes;
    }

    /// <summary>
    /// Tells whether a subject marks a forwarded message.
    /// </summary>
    /// <param name="subject">The subject.</param>
    /// <returns>Whether it starts with a forward prefix.</returns>
    public static bool IsForwardSubject(string subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        return ForwardPrefix().IsMatch(subject);
    }

    /// <summary>
    /// Removes zero-width and similar padding characters that marketing mail uses to fill the preview line.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The text without them.</returns>
    public static string RemoveInvisible(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = AlwaysInvisible().Replace(text, string.Empty);
        return JoinerRuns().Replace(result, string.Empty);
    }

    /// <summary>
    /// Removes the quoted block (<c>&gt;</c>) at the end of the text, the line announcing it and, unless the message
    /// is a forward, everything after an "original message" marker. Quotes that have text below them (inline replies,
    /// bottom posting) are kept, because the answers only make sense next to the questions.
    /// </summary>
    /// <param name="text">The text with <c>\n</c> line endings.</param>
    /// <param name="isForward">Whether the message is a forward, so markers do not cut its content.</param>
    /// <returns>The text without the earlier messages.</returns>
    public static string RemoveQuotes(string text, bool isForward = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.Split('\n');
        var end = isForward ? lines.Length : FindCutLine(lines);

        // Walk up over the trailing quoted and blank lines.
        var last = end - 1;
        var hasQuote = false;
        while (last >= 0 && (string.IsNullOrWhiteSpace(lines[last]) || IsQuoted(lines[last])))
        {
            hasQuote |= IsQuoted(lines[last]);
            last--;
        }

        var keepEnd = hasQuote ? last + 1 : end;
        if (hasQuote && last >= 0 && Attribution().IsMatch(lines[last].Trim()))
        {
            keepEnd = last > 0 && WrappedAttributionStart().IsMatch(lines[last - 1].Trim()) ? last - 1 : last;
        }

        var builder = new StringBuilder();
        builder.AppendJoin('\n', lines.Take(keepEnd));
        return BlankLines().Replace(builder.ToString(), "\n\n").Trim();
    }

    /// <summary>
    /// Finds the first line of a reply chain that starts below a separator.
    /// </summary>
    /// <param name="lines">The lines.</param>
    /// <returns>The index of the separator line, or the number of lines when there is none.</returns>
    private static int FindCutLine(string[] lines)
    {
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (OriginalMessageMarker().IsMatch(line))
            {
                return i;
            }

            // Outlook: a line of underscores directly followed by the header block of the replied mail.
            if (UnderscoreRule().IsMatch(line) && i + 1 < lines.Length && HeaderBlockStart().IsMatch(lines[i + 1].Trim()))
            {
                return i;
            }
        }

        return lines.Length;
    }

    /// <summary>
    /// Tells whether a line is part of a quoted block.
    /// </summary>
    /// <param name="line">The line.</param>
    /// <returns>Whether it starts with a quote mark.</returns>
    private static bool IsQuoted(string line)
    {
        return line.AsSpan().TrimStart().StartsWith(">");
    }

    /// <summary>
    /// Matches characters that are never visible.
    /// </summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex(@"[\u200B\u2060\uFEFF\u034F\u00AD\u180E]", RegexOptions.None, 1000)]
    private static partial Regex AlwaysInvisible();

    /// <summary>
    /// Matches runs of joiners (and the spaces between them) used as padding; a single joiner inside an emoji or a
    /// Persian word is kept.
    /// </summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex(@"[\u200C\u200D](?:[ \u00A0]*[\u200C\u200D])+", RegexOptions.None, 1000)]
    private static partial Regex JoinerRuns();

    /// <summary>
    /// Matches runs of empty lines.
    /// </summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex(@"\n(?:[ \t\u00A0]*\n){2,}", RegexOptions.None, 1000)]
    private static partial Regex BlankLines();

    /// <summary>
    /// Matches a forward prefix of a subject.
    /// </summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex(@"^\s*(fwd?|转发|轉發|转寄)\s*[:：]", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex ForwardPrefix();

    /// <summary>
    /// Matches the marker lines of Outlook, Thunderbird and QQ mail that start the replied message.
    /// </summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex(@"^[-_ ]*(Original Message|Reply Message|原始邮件|原邮件|原始郵件)[-_ ]*$", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex OriginalMessageMarker();

    /// <summary>
    /// Matches a long line of underscores.
    /// </summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex("^_{10,}$", RegexOptions.None, 1000)]
    private static partial Regex UnderscoreRule();

    /// <summary>
    /// Matches the first header line of a replied message.
    /// </summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex(@"^(From|发件人|發件人|寄件者)\s*[:：]", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex HeaderBlockStart();

    /// <summary>
    /// Matches the line that announces a quote, in English and Chinese; it always ends with a colon.
    /// </summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex(@"(wrote|写道|寫道)\s*[:：]\s*$", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex Attribution();

    /// <summary>
    /// Matches the first half of an announcement that a mail client wrapped onto two lines: it starts with "On" and
    /// holds a date, an address or a bracket, which a plain sentence does not.
    /// </summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex(@"^(On|在)\s(?=.*[\d@<]).*[^:：]$", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex WrappedAttributionStart();
}
