using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;

namespace Swiftlet.Application.Ai;

/// <summary>
/// The outcome of putting translations back into a message.
/// </summary>
/// <param name="Html">The HTML with the translations.</param>
/// <param name="Applied">How many pieces of text were replaced.</param>
/// <param name="Skipped">How many pieces of text stay in the original language, because there was no usable translation.</param>
public sealed record HtmlTranslationResult(string Html, int Applied, int Skipped);

/// <summary>
/// Why a translation of one piece of text cannot be used.
/// </summary>
public enum HtmlTranslationProblem
{
    /// <summary>
    /// The translation can be used.
    /// </summary>
    None,

    /// <summary>
    /// There is no translation, because the model gave no usable list.
    /// </summary>
    Missing,

    /// <summary>
    /// The translation is blank.
    /// </summary>
    Empty,

    /// <summary>
    /// The translation does not carry the markers of the original.
    /// </summary>
    MarkerMismatch,
}

/// <summary>
/// Splits an HTML mail into pieces of text for translation and puts the translations back, so the layout, tables,
/// colors, images and links of the mail stay as they are. A piece is the text of one block (a paragraph, a table cell, a
/// list item); inline elements inside it (bold, links, line breaks, images) are replaced by numbered markers such as
/// <c>&lt;x1&gt;…&lt;/x1&gt;</c>, so attributes, addresses and styles never leave the computer and cannot be changed by
/// the model. A translation that does not carry exactly the same markers is not used.
/// </summary>
public sealed partial class HtmlTranslationPlan
{
    /// <summary>
    /// The elements that start a new piece of text. Everything else is inline.
    /// </summary>
    private static readonly HashSet<string> BlockNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "address", "article", "aside", "blockquote", "body", "button", "caption", "center", "dd", "details", "dialog",
        "div", "dl", "dt", "fieldset", "figcaption", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6",
        "header", "hgroup", "hr", "html", "legend", "li", "main", "menu", "nav", "ol", "p", "pre", "section", "summary",
        "table", "tbody", "td", "tfoot", "th", "thead", "tr", "ul",
    };

    /// <summary>
    /// The elements whose content is never translated.
    /// </summary>
    private static readonly HashSet<string> SkippedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "audio", "canvas", "datalist", "head", "iframe", "input", "math", "noscript", "object", "option", "script",
        "select", "style", "svg", "template", "textarea", "title", "video",
    };

    /// <summary>
    /// The inline elements without content, which become a marker of their own.
    /// </summary>
    private static readonly HashSet<string> VoidNames = new(StringComparer.OrdinalIgnoreCase) { "br", "img", "wbr" };

    /// <summary>
    /// The selector of everything that cannot sit inside a piece of text.
    /// </summary>
    private static readonly string NotInlineSelector = string.Join(',', BlockNames.Concat(SkippedNames));

    /// <summary>
    /// The deepest nesting of elements that is translated; a deeper (hostile) message gets no pieces, so the recursion
    /// below cannot overflow the stack.
    /// </summary>
    private const int MaxDepth = 150;

    /// <summary>
    /// The largest number of elements that is translated.
    /// </summary>
    private const int MaxElements = 20_000;

    /// <summary>
    /// The longest piece of text when the caller names no limit.
    /// </summary>
    public const int DefaultMaxPieceCharacters = 4000;

    /// <summary>
    /// The parsed message.
    /// </summary>
    private readonly IHtmlDocument _document;

    /// <summary>
    /// The pieces of text, in document order.
    /// </summary>
    private readonly List<Piece> _pieces = [];

    /// <summary>
    /// The longest piece of text; a longer one is cut into several.
    /// </summary>
    private readonly int _maxPieceCharacters;

    /// <summary>
    /// Whether <see cref="Apply"/> has changed the document.
    /// </summary>
    private bool _applied;

    /// <summary>
    /// Initializes a new instance of the <see cref="HtmlTranslationPlan"/> class.
    /// </summary>
    /// <param name="document">The parsed message.</param>
    /// <param name="maxPieceCharacters">The longest piece of text.</param>
    private HtmlTranslationPlan(IHtmlDocument document, int maxPieceCharacters)
    {
        _document = document;
        _maxPieceCharacters = maxPieceCharacters;
    }

    /// <summary>
    /// Gets the texts to translate, with markers for the inline elements in them.
    /// </summary>
    public IReadOnlyList<string> Texts => [.. _pieces.Select(p => p.Markup)];

    /// <summary>
    /// Parses a message and finds the texts in it.
    /// </summary>
    /// <param name="html">The HTML of the message.</param>
    /// <param name="maxPieceCharacters">
    /// The longest piece of text: a longer block (often a whole mail separated by line breaks only) is cut at its line
    /// breaks, between its elements or inside its text.
    /// </param>
    /// <returns>The plan; it has no texts when the message has nothing to translate.</returns>
    public static HtmlTranslationPlan Create(string html, int maxPieceCharacters = DefaultMaxPieceCharacters)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPieceCharacters, 1);
        var document = new HtmlParser().ParseDocument(html);
        var plan = new HtmlTranslationPlan(document, maxPieceCharacters);
        if (document.Body is { } body && IsWithinLimits(body))
        {
            plan.Walk(body, false);
        }

        return plan;
    }

    /// <summary>
    /// Checks the size and nesting of a message without recursion.
    /// </summary>
    /// <param name="root">The element to measure.</param>
    /// <returns><see langword="true"/> when the message is small and shallow enough to be walked.</returns>
    private static bool IsWithinLimits(IElement root)
    {
        var count = 0;
        var stack = new Stack<(IElement Element, int Depth)>();
        stack.Push((root, 1));
        while (stack.Count > 0)
        {
            var (element, depth) = stack.Pop();
            if (depth > MaxDepth || ++count > MaxElements)
            {
                return false;
            }

            foreach (var child in element.Children)
            {
                stack.Push((child, depth + 1));
            }
        }

        return true;
    }

    /// <summary>
    /// Gets the readable text of a translation, without its markers.
    /// </summary>
    /// <param name="translation">The translation of one text.</param>
    /// <returns>The plain text.</returns>
    public static string PlainText(string translation)
    {
        ArgumentNullException.ThrowIfNull(translation);
        return Unescape(Marker().Replace(translation, string.Empty));
    }

    /// <summary>
    /// Tells whether <see cref="Apply"/> could use a translation, without changing the message.
    /// </summary>
    /// <param name="index">The position of the text in <see cref="Texts"/>.</param>
    /// <param name="translation">The translation; <see langword="null"/> for none.</param>
    /// <returns>What is wrong with it, if anything.</returns>
    public HtmlTranslationProblem Check(int index, string? translation)
    {
        if (translation is null)
        {
            return HtmlTranslationProblem.Missing;
        }

        if (string.IsNullOrWhiteSpace(translation))
        {
            return HtmlTranslationProblem.Empty;
        }

        return Rebuild(_pieces[index], translation) is null
            ? HtmlTranslationProblem.MarkerMismatch
            : HtmlTranslationProblem.None;
    }

    /// <summary>
    /// Gets the parts of a text between its markers that hold words, for a model that cannot keep the markers.
    /// </summary>
    /// <param name="index">The position of the text in <see cref="Texts"/>.</param>
    /// <returns>The parts, without markers and without the whitespace around them.</returns>
    public IReadOnlyList<string> Segments(int index)
    {
        var markup = _pieces[index].Markup;
        return [.. SegmentRanges(markup).Select(r => markup[r])];
    }

    /// <summary>
    /// Puts translations of the <see cref="Segments"/> of a text between its markers, which stay exactly where they were.
    /// </summary>
    /// <param name="index">The position of the text in <see cref="Texts"/>.</param>
    /// <param name="translations">One translation per segment.</param>
    /// <returns>
    /// The translation of the text, or <see langword="null"/> when a segment has none.
    /// </returns>
    public string? Compose(int index, IReadOnlyList<string?> translations)
    {
        ArgumentNullException.ThrowIfNull(translations);
        var markup = _pieces[index].Markup;
        var ranges = SegmentRanges(markup).ToList();
        if (translations.Count != ranges.Count || translations.Any(string.IsNullOrWhiteSpace))
        {
            return null;
        }

        var result = new StringBuilder();
        var position = 0;
        for (var i = 0; i < ranges.Count; i++)
        {
            var (start, length) = ranges[i].GetOffsetAndLength(markup.Length);
            result.Append(markup, position, start - position).Append(translations[i]!.Trim());
            position = start + length;
        }

        return result.Append(markup, position, markup.Length - position).ToString();
    }

    /// <summary>
    /// Finds the parts of a text between its markers that hold words; the whitespace around each is left outside.
    /// </summary>
    /// <param name="markup">The text with its markers.</param>
    /// <returns>Where the parts are.</returns>
    private static IEnumerable<Range> SegmentRanges(string markup)
    {
        var position = 0;
        foreach (var (index, length) in Marker().Matches(markup).Select(m => (m.Index, m.Length)).Append((markup.Length, 0)))
        {
            var start = position;
            var end = index;
            position = index + length;
            while (start < end && char.IsWhiteSpace(markup[start]))
            {
                start++;
            }

            while (end > start && char.IsWhiteSpace(markup[end - 1]))
            {
                end--;
            }

            if (Unescape(markup[start..end]).Any(char.IsLetter))
            {
                yield return start..end;
            }
        }
    }

    /// <summary>
    /// Puts translations into the message. A text without a usable translation stays as it was. Call it once.
    /// </summary>
    /// <param name="translations">One entry per text of <see cref="Texts"/>; <see langword="null"/> for none.</param>
    /// <param name="spaceAfterSentences">
    /// Whether the translation puts a space between sentences, as English does: a long text cut between two Chinese
    /// sentences has none there.
    /// </param>
    /// <returns>The message with the translations.</returns>
    public HtmlTranslationResult Apply(IReadOnlyList<string?> translations, bool spaceAfterSentences = false)
    {
        ArgumentNullException.ThrowIfNull(translations);
        if (_applied)
        {
            throw new InvalidOperationException("The translations were already applied.");
        }

        _applied = true;
        var applied = 0;
        for (var i = 0; i < _pieces.Count; i++)
        {
            var translation = i < translations.Count ? translations[i] : null;
            if (!string.IsNullOrWhiteSpace(translation)
                && Replace(_pieces[i], translation, spaceAfterSentences && _pieces[i].EndsCutSentence))
            {
                applied++;
            }
        }

        return new HtmlTranslationResult(
            _document.DocumentElement.OuterHtml, applied, _pieces.Count - applied);
    }

    /// <summary>
    /// Restores the characters that were escaped for the model.
    /// </summary>
    /// <param name="text">The escaped text.</param>
    /// <returns>The text.</returns>
    private static string Unescape(string text)
    {
        return Entity().Replace(text, m => m.Value switch
        {
            "&lt;" => "<",
            "&gt;" => ">",
            "&quot;" or "&#34;" => "\"",
            "&apos;" or "&#39;" => "'",
            "&nbsp;" => " ",
            _ => "&",
        });
    }

    /// <summary>
    /// Escapes a text so that it cannot be mistaken for a marker.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The escaped text.</returns>
    private static string Escape(string text)
    {
        return text.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);
    }

    /// <summary>
    /// Finds the pieces of text of a block.
    /// </summary>
    /// <param name="block">The block.</param>
    /// <param name="preformatted">Whether its whitespace counts.</param>
    private void Walk(IElement block, bool preformatted)
    {
        var run = new List<INode>();
        foreach (var child in block.ChildNodes.ToList())
        {
            if (IsInline(child))
            {
                run.Add(child);
                continue;
            }

            Flush(run, preformatted);
            if (child is IElement element && !SkippedNames.Contains(element.LocalName))
            {
                Walk(element, preformatted || string.Equals(element.LocalName, "pre", StringComparison.OrdinalIgnoreCase));
            }
        }

        Flush(run, preformatted);
    }

    /// <summary>
    /// Determines whether a node is part of the text around it.
    /// </summary>
    /// <param name="node">The node.</param>
    /// <returns><see langword="true"/> for text and inline elements without blocks inside.</returns>
    private static bool IsInline(INode node)
    {
        return node switch
        {
            IText => true,
            IElement element => !BlockNames.Contains(element.LocalName)
                && !SkippedNames.Contains(element.LocalName)
                && element.QuerySelector(NotInlineSelector) is null,
            _ => false,
        };
    }

    /// <summary>
    /// Turns the nodes collected so far into pieces of text.
    /// </summary>
    /// <param name="run">The nodes; emptied.</param>
    /// <param name="preformatted">Whether whitespace counts.</param>
    private void Flush(List<INode> run, bool preformatted)
    {
        if (run.Count == 0)
        {
            return;
        }

        if (MarkupLength(run, preformatted) <= _maxPieceCharacters)
        {
            AddPiece(run, preformatted);
        }
        else
        {
            AddSplit(run, preformatted);
        }

        run.Clear();
    }

    /// <summary>
    /// Cuts sibling nodes that are too long for one piece into several, preferably at line breaks. A line break at a cut
    /// belongs to no piece, so no translation can lose it.
    /// </summary>
    /// <param name="nodes">The nodes.</param>
    /// <param name="preformatted">Whether whitespace counts.</param>
    private void AddSplit(IReadOnlyList<INode> nodes, bool preformatted)
    {
        var group = new List<INode>();

        // The group as it is written, so that the numbers of its markers count with their real length.
        var written = new StringBuilder();
        var markers = new Dictionary<int, IElement>();
        var hasWords = false;
        foreach (var node in nodes)
        {
            Append(node, written, markers, preformatted, ref hasWords);
            while (group.Count > 0 && written.Length > _maxPieceCharacters)
            {
                // Up to the last line break, if there is one; what follows it stays for the next piece.
                var lineBreak = group.FindLastIndex(IsLineBreak);
                var taken = lineBreak > 0 ? lineBreak : group.Count;
                AddCutPiece(group.Take(taken), preformatted);
                group.RemoveRange(0, taken);

                written.Clear();
                markers.Clear();
                foreach (var kept in group.Append(node))
                {
                    Append(kept, written, markers, preformatted, ref hasWords);
                }
            }

            if (written.Length <= _maxPieceCharacters)
            {
                group.Add(node);
                continue;
            }

            // The group is empty now: this node alone is too long.
            written.Clear();
            markers.Clear();
            switch (node)
            {
                // The element stays where it is and what is inside it is cut the same way.
                case IElement element:
                    AddSplit([.. element.ChildNodes], preformatted);
                    break;
                case IText text:
                    AddSplitText(text, preformatted);
                    break;
            }
        }

        AddCutPiece(group, preformatted);
    }

    /// <summary>
    /// Cuts one long text node into several nodes, each a piece; the whitespace between them belongs to no piece.
    /// </summary>
    /// <param name="text">The node.</param>
    /// <param name="preformatted">Whether whitespace counts.</param>
    private void AddSplitText(IText text, bool preformatted)
    {
        if (text.Parent is not { } parent)
        {
            return;
        }

        foreach (var chunk in SplitForSending(text.Data, preformatted))
        {
            if (chunk.Text.Length > 0)
            {
                var part = _document.CreateTextNode(chunk.Text);
                parent.InsertBefore(part, text);
                AddPiece([part], preformatted, isCut: true);
            }

            if (chunk.Separator.Length > 0)
            {
                parent.InsertBefore(_document.CreateTextNode(chunk.Separator), text);
            }
        }

        parent.RemoveChild(text);
    }

    /// <summary>
    /// Cuts a text so that every part fits once it is escaped for the model, which makes some characters longer.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="preformatted">Whether whitespace counts.</param>
    /// <returns>The parts.</returns>
    private IEnumerable<AiTextChunk> SplitForSending(string text, bool preformatted)
    {
        var pending = new Stack<AiTextChunk>(
            AiTextChunker.Split(text, _maxPieceCharacters, byLines: preformatted).Reverse());
        while (pending.TryPop(out var chunk))
        {
            var length = Escape(chunk.Text).Length;
            if (length <= _maxPieceCharacters || chunk.Text.Length <= 1)
            {
                yield return chunk;
                continue;
            }

            // Shorter by the share the escapes added, and always shorter than before, so this ends.
            var limit = (int)Math.Clamp((long)chunk.Text.Length * _maxPieceCharacters / length, 1, chunk.Text.Length - 1);
            var parts = AiTextChunker.Split(chunk.Text, limit, byLines: preformatted);
            pending.Push(parts[^1] with { Separator = parts[^1].Separator + chunk.Separator });
            for (var i = parts.Count - 2; i >= 0; i--)
            {
                pending.Push(parts[i]);
            }
        }
    }

    /// <summary>
    /// Measures sibling nodes as they would be written into one piece.
    /// </summary>
    /// <param name="nodes">The nodes.</param>
    /// <param name="preformatted">Whether whitespace counts.</param>
    /// <returns>The number of characters.</returns>
    private static int MarkupLength(IEnumerable<INode> nodes, bool preformatted)
    {
        var builder = new StringBuilder();
        var markers = new Dictionary<int, IElement>();
        var hasWords = false;
        foreach (var node in nodes)
        {
            Append(node, builder, markers, preformatted, ref hasWords);
        }

        return builder.Length;
    }

    /// <summary>
    /// Determines whether a node is a line break.
    /// </summary>
    /// <param name="node">The node.</param>
    /// <returns><see langword="true"/> for a <c>br</c> element.</returns>
    private static bool IsLineBreak(INode node)
    {
        return node is IElement element && string.Equals(element.LocalName, "br", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Determines whether a node only separates the text around it.
    /// </summary>
    /// <param name="node">The node.</param>
    /// <returns><see langword="true"/> for a line break and for whitespace.</returns>
    private static bool IsBreakOrSpace(INode node)
    {
        return IsLineBreak(node) || (node is IText text && string.IsNullOrWhiteSpace(text.Data));
    }

    /// <summary>
    /// Adds a piece cut out of a longer run; line breaks and whitespace at either end of it stay outside.
    /// </summary>
    /// <param name="nodes">The nodes.</param>
    /// <param name="preformatted">Whether whitespace counts.</param>
    private void AddCutPiece(IEnumerable<INode> nodes, bool preformatted)
    {
        var run = nodes.SkipWhile(IsBreakOrSpace).Reverse().SkipWhile(IsBreakOrSpace).Reverse().ToList();
        AddPiece(run, preformatted, isCut: true);
    }

    /// <summary>
    /// Turns sibling nodes into a piece of text, if they hold any words.
    /// </summary>
    /// <param name="run">The nodes.</param>
    /// <param name="preformatted">Whether whitespace counts.</param>
    /// <param name="isCut">Whether the nodes were cut out of a longer text.</param>
    private void AddPiece(IReadOnlyList<INode> run, bool preformatted, bool isCut = false)
    {
        var markers = new Dictionary<int, IElement>();
        var builder = new StringBuilder();
        var hasWords = false;
        foreach (var node in run)
        {
            Append(node, builder, markers, preformatted, ref hasWords);
        }

        if (hasWords)
        {
            var raw = builder.ToString();
            var lead = !preformatted && raw.StartsWith(' ');
            var trail = !preformatted && raw.EndsWith(' ');
            var markup = preformatted ? raw : raw.Trim(' ');
            if (markup.Length > 0)
            {
                var endsSentence = isCut && !trail && AiTextChunker.EndsWideSentence(PlainText(markup));
                _pieces.Add(new Piece([.. run], markers, markup, lead, trail, preformatted, endsSentence));
            }
        }
    }

    /// <summary>
    /// Writes a node into the text of a piece.
    /// </summary>
    /// <param name="node">The node.</param>
    /// <param name="builder">The text so far.</param>
    /// <param name="markers">The elements replaced by markers.</param>
    /// <param name="preformatted">Whether whitespace counts.</param>
    /// <param name="hasWords">Set when a letter was written.</param>
    private static void Append(
        INode node,
        StringBuilder builder,
        Dictionary<int, IElement> markers,
        bool preformatted,
        ref bool hasWords)
    {
        switch (node)
        {
            case IText text:
                var data = preformatted ? text.Data : Whitespace().Replace(text.Data, " ");
                hasWords |= data.Any(char.IsLetter);
                builder.Append(Escape(data));
                break;
            case IElement element:
                var id = markers.Count + 1;
                markers[id] = element;
                if (VoidNames.Contains(element.LocalName))
                {
                    builder.Append("<x").Append(id).Append("/>");
                    break;
                }

                builder.Append("<x").Append(id).Append('>');
                foreach (var child in element.ChildNodes)
                {
                    Append(child, builder, markers, preformatted, ref hasWords);
                }

                builder.Append("</x").Append(id).Append('>');
                break;
        }
    }

    /// <summary>
    /// Replaces the nodes of a piece by its translation.
    /// </summary>
    /// <param name="piece">The piece.</param>
    /// <param name="translation">The translation, with the markers of the piece.</param>
    /// <param name="addSpace">Whether a space follows the translation.</param>
    /// <returns><see langword="true"/> if the translation was used.</returns>
    private bool Replace(Piece piece, string translation, bool addSpace)
    {
        var fragment = Rebuild(piece, translation);
        if (fragment is null || piece.Nodes[0].Parent is not { } parent)
        {
            return false;
        }

        if (addSpace)
        {
            fragment.AppendChild(_document.CreateTextNode(" "));
        }

        var first = piece.Nodes[0];
        foreach (var node in fragment.ChildNodes.ToList())
        {
            parent.InsertBefore(node, first);
        }

        foreach (var old in piece.Nodes)
        {
            parent.RemoveChild(old);
        }

        return true;
    }

    /// <summary>
    /// Builds the new nodes of a piece from its translation.
    /// </summary>
    /// <param name="piece">The piece.</param>
    /// <param name="translation">The translation.</param>
    /// <returns>The nodes, or <see langword="null"/> when the markers do not match the original.</returns>
    private IDocumentFragment? Rebuild(Piece piece, string translation)
    {
        translation = CollapseVoidPairs(piece, piece.Preformatted ? translation : translation.Trim());
        var fragment = _document.CreateDocumentFragment();
        var open = new Stack<(int Id, INode Element)>();
        var used = new HashSet<int>();
        INode current = fragment;
        if (piece.LeadingSpace)
        {
            current.AppendChild(_document.CreateTextNode(" "));
        }

        var position = 0;
        foreach (Match marker in Marker().Matches(translation))
        {
            AppendText(current, translation[position..marker.Index]);
            position = marker.Index + marker.Length;
            var closing = marker.Groups[1].Length > 0;
            var selfClosing = marker.Groups[3].Length > 0;
            var id = int.Parse(marker.Groups[2].ValueSpan, System.Globalization.CultureInfo.InvariantCulture);
            if (!piece.Markers.TryGetValue(id, out var original))
            {
                return null;
            }

            var isVoid = VoidNames.Contains(original.LocalName);
            if (closing)
            {
                if (selfClosing || open.Count == 0 || open.Peek().Id != id)
                {
                    return null;
                }

                open.Pop();
                current = open.Count == 0 ? fragment : open.Peek().Element;
                continue;
            }

            // An empty element may be written either way (a model often collapses <x1></x1> to <x1/>); one with content
            // may not, or its text would be lost, and a void one is always written empty.
            var collapsedEmpty = selfClosing && !isVoid && !original.HasChildNodes;
            if (!used.Add(id) || (selfClosing != isVoid && !collapsedEmpty))
            {
                return null;
            }

            var copy = original.Clone(false);
            current.AppendChild(copy);
            if (!selfClosing)
            {
                open.Push((id, copy));
                current = copy;
            }
        }

        AppendText(current, translation[position..]);
        if (open.Count > 0 || used.Count != piece.Markers.Count)
        {
            return null;
        }

        if (piece.TrailingSpace)
        {
            fragment.AppendChild(_document.CreateTextNode(" "));
        }

        return fragment;
    }

    /// <summary>
    /// Rewrites a void element that the model wrote as an empty pair, such as <c>&lt;x1&gt;&lt;/x1&gt;</c>, into its
    /// own form. A pair with anything inside is left alone and rejected.
    /// </summary>
    /// <param name="piece">The piece.</param>
    /// <param name="translation">The translation.</param>
    /// <returns>The translation.</returns>
    private static string CollapseVoidPairs(Piece piece, string translation)
    {
        return EmptyPair().Replace(translation, m =>
        {
            var id = int.Parse(m.Groups[1].ValueSpan, System.Globalization.CultureInfo.InvariantCulture);
            return piece.Markers.TryGetValue(id, out var original) && VoidNames.Contains(original.LocalName)
                ? $"<x{m.Groups[1].Value}/>"
                : m.Value;
        });
    }

    /// <summary>
    /// Adds text to a node, if there is any.
    /// </summary>
    /// <param name="target">The node.</param>
    /// <param name="escaped">The text as the model wrote it.</param>
    private void AppendText(INode target, string escaped)
    {
        if (escaped.Length > 0)
        {
            target.AppendChild(_document.CreateTextNode(Unescape(escaped)));
        }
    }

    /// <summary>
    /// Matches runs of whitespace that HTML shows as one space.
    /// </summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex("[ \t\r\n\f]+", RegexOptions.None, 1000)]
    private static partial Regex Whitespace();

    /// <summary>
    /// Matches a marker: group 1 is the slash of a closing one, group 2 its number, group 3 the slash of an empty one.
    /// </summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex("<(/?)x(\\d{1,4})(/?)>", RegexOptions.None, 1000)]
    private static partial Regex Marker();

    /// <summary>
    /// Matches an opening marker followed at once by its closing one; group 1 is the number.
    /// </summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex("<x(\\d{1,4})></x\\1>", RegexOptions.None, 1000)]
    private static partial Regex EmptyPair();

    /// <summary>
    /// Matches the escapes used for the model, and the common ones a model may write on its own.
    /// </summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex("&(?:amp|lt|gt|quot|apos|nbsp|#34|#39);", RegexOptions.None, 1000)]
    private static partial Regex Entity();

    /// <summary>
    /// One piece of text of the message.
    /// </summary>
    /// <param name="Nodes">The nodes the text came from.</param>
    /// <param name="Markers">The inline elements behind the markers.</param>
    /// <param name="Markup">The text with its markers.</param>
    /// <param name="LeadingSpace">Whether the original started with a space.</param>
    /// <param name="TrailingSpace">Whether the original ended with a space.</param>
    /// <param name="Preformatted">Whether whitespace counts in it.</param>
    /// <param name="EndsCutSentence">Whether it was cut out of a longer text right after a Chinese sentence.</param>
    private sealed record Piece(
        IReadOnlyList<INode> Nodes,
        IReadOnlyDictionary<int, IElement> Markers,
        string Markup,
        bool LeadingSpace,
        bool TrailingSpace,
        bool Preformatted,
        bool EndsCutSentence);
}
