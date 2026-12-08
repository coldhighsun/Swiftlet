namespace Swiftlet.Application.Ai;

/// <summary>
/// One part of a long text.
/// </summary>
/// <param name="Text">The part; empty only when there was nothing but whitespace to cut off.</param>
/// <param name="Separator">The whitespace that followed it, possibly none.</param>
public readonly record struct AiTextChunk(string Text, string Separator);

/// <summary>
/// Cuts a long text into parts small enough for one request each. Joining every part and its separator gives the text
/// back unchanged.
/// </summary>
public static class AiTextChunker
{
    /// <summary>
    /// Cuts a text. A cut is made in the second half of the allowed length, at a blank line, a line break, the end of a
    /// sentence or a space, in this order; failing all of them, at the limit.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="maxCharacters">The longest part.</param>
    /// <param name="byLines">Whether line breaks matter; not so in HTML source, where they fall anywhere.</param>
    /// <returns>The parts; one for a text within the limit.</returns>
    public static IReadOnlyList<AiTextChunk> Split(string text, int maxCharacters, bool byLines = true)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCharacters, 1);
        var chunks = new List<AiTextChunk>();
        var position = 0;
        while (text.Length - position > maxCharacters)
        {
            var cut = FindCut(text, position, maxCharacters, byLines);
            var end = cut;
            while (end > position && char.IsWhiteSpace(text[end - 1]))
            {
                end--;
            }

            var next = cut;
            while (next < text.Length && char.IsWhiteSpace(text[next]))
            {
                next++;
            }

            chunks.Add(new AiTextChunk(text[position..end], text[end..next]));
            position = next;
        }

        if (position < text.Length || chunks.Count == 0)
        {
            chunks.Add(new AiTextChunk(text[position..], string.Empty));
        }

        return chunks;
    }

    /// <summary>
    /// Determines whether a text ends a sentence the way Chinese does, with no space before the next one. A cut there
    /// needs a space once the sentences are translated into English; a cut elsewhere without whitespace may be inside a
    /// word or a link and must not get one.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns><see langword="true"/> when it ends with a wide full stop, exclamation or question mark.</returns>
    public static bool EndsWideSentence(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length > 0 && IsWideSentenceEnd(text[^1]);
    }

    /// <summary>
    /// Finds where the part starting at a position ends.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="start">Where the part starts.</param>
    /// <param name="length">The longest part; more than this follows the start.</param>
    /// <param name="byLines">Whether line breaks matter.</param>
    /// <returns>The position after the last character of the part.</returns>
    private static int FindCut(string text, int start, int length, bool byLines)
    {
        var limit = start + length;
        var earliest = start + Math.Max(1, length / 2);
        if (byLines)
        {
            if (FindLast(earliest, limit, i => text[i] == '\n' && IsBlankLineBefore(text, i)) is { } blank)
            {
                return blank;
            }

            if (FindLast(earliest, limit, i => text[i] == '\n') is { } line)
            {
                return line;
            }
        }

        if (FindLast(earliest, limit, i => IsSentenceEnd(text, i - 1)) is { } sentence)
        {
            return sentence;
        }

        if (FindLast(earliest, limit, i => char.IsWhiteSpace(text[i])) is { } space)
        {
            return space;
        }

        // Never between the two halves of a character outside the basic plane.
        return limit - 1 > start && char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit;
    }

    /// <summary>
    /// Finds the last position of a range that fits.
    /// </summary>
    /// <param name="first">The first position to look at.</param>
    /// <param name="last">The last position to look at.</param>
    /// <param name="fits">Whether a position is a place to cut.</param>
    /// <returns>The position, or <see langword="null"/>.</returns>
    private static int? FindLast(int first, int last, Func<int, bool> fits)
    {
        for (var i = last; i >= first; i--)
        {
            if (fits(i))
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>
    /// Determines whether only spaces separate a line break from the one before it.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="lineBreak">The position of a line break.</param>
    /// <returns><see langword="true"/> when the line it ends is blank.</returns>
    private static bool IsBlankLineBefore(string text, int lineBreak)
    {
        var i = lineBreak - 1;
        while (i >= 0 && text[i] is ' ' or '\t' or '\r')
        {
            i--;
        }

        return i >= 0 && text[i] == '\n';
    }

    /// <summary>
    /// Determines whether a character ends a sentence without a following space.
    /// </summary>
    /// <param name="value">The character.</param>
    /// <returns><see langword="true"/> for a wide full stop, exclamation or question mark.</returns>
    private static bool IsWideSentenceEnd(char value)
    {
        return value is '。' or '！' or '？';
    }

    /// <summary>
    /// Determines whether a sentence ends with the character at a position.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="index">The position; a character follows it.</param>
    /// <returns><see langword="true"/> for a Chinese full stop, or a Latin one followed by whitespace.</returns>
    private static bool IsSentenceEnd(string text, int index)
    {
        return IsWideSentenceEnd(text[index])
            || (text[index] is '.' or '!' or '?' && char.IsWhiteSpace(text[index + 1]));
    }
}
