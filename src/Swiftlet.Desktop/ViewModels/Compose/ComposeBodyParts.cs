namespace Swiftlet.Desktop.ViewModels.Compose;

/// <summary>
/// A message body split into what the user wrote, the signature added by the window and the quoted or forwarded mail
/// below them, with <c>\n</c> line ends.
/// </summary>
/// <param name="Own">The user's text, without surrounding empty lines and without the signature.</param>
/// <param name="Quote">The quoted or forwarded part; empty if there is none.</param>
/// <param name="Signature">The signature block (see <see cref="SignatureText.Block"/>) that ended the user's text; empty if there is none.</param>
public sealed record ComposeBodyParts(string Own, string Quote, string Signature = "")
{
    /// <summary>
    /// Splits a body. The quote is looked for where it was put in; if it was edited, at its first line, and failing that
    /// at the first quoted line (with the attribution line above it). Everything from there on counts as quote, so doubt
    /// leaves text unchanged rather than rewriting other people's words.
    /// </summary>
    /// <param name="body">The body.</param>
    /// <param name="originalQuote">The quote the window was opened with; empty for a new message.</param>
    /// <param name="signature">
    /// The signature block the window added; when the user's text ends with it, it is cut off into
    /// <see cref="Signature"/>. Empty for none.
    /// </param>
    /// <returns>The parts.</returns>
    public static ComposeBodyParts Split(string body, string originalQuote, string signature = "")
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(originalQuote);
        ArgumentNullException.ThrowIfNull(signature);
        var text = body.ReplaceLineEndings("\n");
        var quote = originalQuote.ReplaceLineEndings("\n");
        if (quote.Length > 0 && text.EndsWith(quote, StringComparison.Ordinal))
        {
            return CutSignature(Create(text, text.Length - quote.Length), signature);
        }

        var lines = text.Split('\n');
        var header = quote.Split('\n')[0];
        var start = header.Length > 0 ? Array.IndexOf(lines, header) : -1;
        if (start < 0)
        {
            start = Array.FindIndex(lines, line => line.StartsWith('>'));
            if (start > 0 && (lines[start - 1].EndsWith(':') || lines[start - 1].EndsWith('：')))
            {
                start--;
            }
        }

        return CutSignature(Create(text, start < 0 ? text.Length : lines.Take(start).Sum(line => line.Length + 1)), signature);
    }

    /// <summary>
    /// Puts a text of the user above a quote, separated by an empty line, with the signature between them.
    /// </summary>
    /// <param name="own">The user's text.</param>
    /// <param name="quote">The quote; may be empty.</param>
    /// <param name="signature">The signature block; empty for none.</param>
    /// <returns>The body.</returns>
    public static string Join(string own, string quote, string signature = "")
    {
        ArgumentNullException.ThrowIfNull(own);
        ArgumentNullException.ThrowIfNull(quote);
        ArgumentNullException.ThrowIfNull(signature);
        var text = own.ReplaceLineEndings("\n").Trim('\n');
        if (signature.Length > 0)
        {
            // Without a text of the user, two empty lines keep room to type above the signature.
            text = text.Length == 0 ? $"\n\n{signature}" : $"{text}\n\n{signature}";
        }

        return quote.Length == 0 ? text : $"{text}\n\n{quote}";
    }

    /// <summary>
    /// Cuts the signature off the end of the user's text.
    /// </summary>
    /// <param name="parts">The parts, without a signature.</param>
    /// <param name="signature">The signature block to look for; empty for none.</param>
    /// <returns>The parts, with the signature separated when the text ends with it.</returns>
    private static ComposeBodyParts CutSignature(ComposeBodyParts parts, string signature)
    {
        var block = signature.ReplaceLineEndings("\n").Trim('\n');
        if (block.Length == 0)
        {
            return parts;
        }

        // Whole lines are compared without trailing spaces, because an editor or a mail client may drop the one of "-- ".
        // The last match wins, and text typed below the signature stays the user's own text.
        var blockLines = block.Split('\n').Select(line => line.TrimEnd()).ToArray();
        var lines = parts.Own.Split('\n');
        for (var start = lines.Length - blockLines.Length; start >= 0; start--)
        {
            if (!MatchesAt(lines, start, blockLines))
            {
                continue;
            }

            var rest = lines.Take(start).Concat(lines.Skip(start + blockLines.Length));
            return parts with { Own = string.Join('\n', rest).TrimStart('\n').TrimEnd(), Signature = block };
        }

        return parts;
    }

    /// <summary>
    /// Tells whether lines of the text equal the lines of a signature block, ignoring trailing white space.
    /// </summary>
    /// <param name="lines">The lines of the text.</param>
    /// <param name="start">The index of the first line to compare.</param>
    /// <param name="blockLines">The lines of the block, without trailing white space.</param>
    /// <returns><see langword="true"/> if every line matches.</returns>
    private static bool MatchesAt(string[] lines, int start, string[] blockLines)
    {
        for (var i = 0; i < blockLines.Length; i++)
        {
            if (!string.Equals(lines[start + i].TrimEnd(), blockLines[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Cuts a body at a position.
    /// </summary>
    /// <param name="text">The body.</param>
    /// <param name="quoteStart">Where the quote starts.</param>
    /// <returns>The parts.</returns>
    private static ComposeBodyParts Create(string text, int quoteStart)
    {
        quoteStart = Math.Min(quoteStart, text.Length);
        return new ComposeBodyParts(text[..quoteStart].Trim('\n'), text[quoteStart..]);
    }
}
