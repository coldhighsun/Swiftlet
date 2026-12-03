using System.Net;
using System.Text;

namespace Swiftlet.Desktop.ViewModels.Compose;

/// <summary>
/// Turns the plain text of a message into the HTML the rich text editor starts with.
/// </summary>
public static class PlainTextHtml
{
    /// <summary>
    /// Converts plain text to an HTML fragment: text is escaped, line breaks stay line breaks, and a run of quoted lines
    /// (<c>&gt; </c>, as reply and forward templates write them) becomes a block quotation.
    /// </summary>
    /// <param name="text">The plain text.</param>
    /// <returns>An HTML fragment.</returns>
    public static string FromPlainText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var html = new StringBuilder();
        var quote = new List<string>();
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var first = true;
        foreach (var line in lines)
        {
            if (IsQuoted(line))
            {
                quote.Add(WebUtility.HtmlEncode(Unquote(line)));
                continue;
            }

            if (quote.Count > 0)
            {
                html.Append("<blockquote>").Append(string.Join("<br>", quote)).Append("</blockquote>");
                quote.Clear();
                first = true;
            }

            if (!first)
            {
                html.Append("<br>");
            }

            html.Append(WebUtility.HtmlEncode(line));
            first = false;
        }

        if (quote.Count > 0)
        {
            html.Append("<blockquote>").Append(string.Join("<br>", quote)).Append("</blockquote>");
        }

        return html.ToString();
    }

    /// <summary>
    /// Determines whether a line is part of a quotation.
    /// </summary>
    /// <param name="line">The line.</param>
    /// <returns><see langword="true"/> if the line starts with the quote mark.</returns>
    private static bool IsQuoted(string line)
    {
        return line.StartsWith('>');
    }

    /// <summary>
    /// Removes the quote mark and the space after it.
    /// </summary>
    /// <param name="line">The quoted line.</param>
    /// <returns>The line without the mark.</returns>
    private static string Unquote(string line)
    {
        var rest = line[1..];
        return rest.StartsWith(' ') ? rest[1..] : rest;
    }
}
