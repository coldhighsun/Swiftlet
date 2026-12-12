using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace Swiftlet.Desktop.Html;

/// <summary>
/// Removes link and form targets that would end the application when followed: the macOS web view adapter creates a
/// <see cref="Uri"/> from every navigation inside a native callback, before any handler of ours runs, so an address
/// .NET cannot parse throws there. The adapters of the other platforms parse without throwing.
/// </summary>
public static partial class HtmlMailDocument
{
    /// <summary>
    /// Takes the place of an unreadable form target. Without one the form would submit to the document itself, or a
    /// button to the address of its form; this scheme is one the view cancels, so nothing happens.
    /// </summary>
    private const string BlockedTarget = "blocked:";

    /// <summary>
    /// Takes away the targets (and SVG animations of them) that lead to an address .NET cannot parse. The result is
    /// serialized only when something was changed, so ordinary mail is left byte for byte as it was.
    /// A <c>mailto:</c> link whose recipients .NET cannot parse, such as two addresses, is rewritten instead where possible.
    /// </summary>
    /// <param name="html">The HTML body, after <see cref="RemoveNavigationTags"/>, which takes out frames, embedded
    /// objects and shadow roots that this does not look into.</param>
    /// <param name="isMacOS">Whether the application runs on macOS; nothing is changed elsewhere.</param>
    /// <returns>The HTML without those targets; the elements and their text stay.</returns>
    internal static string RemoveUnreadableTargets(string html, bool isMacOS)
    {
        if (!isMacOS || !TargetHint().IsMatch(html))
        {
            return html;
        }

        var document = ParseAsBody(html);
        var found = false;
        foreach (var element in document.All.ToList())
        {
            if (IsUnreadableAnimation(element))
            {
                element.Remove();
                found = true;
                continue;
            }

            // A form without a target submits to the document itself.
            if (element.LocalName == "form" && !element.HasAttribute("action"))
            {
                element.SetAttribute("action", BlockedTarget);
                found = true;
            }

            foreach (var attribute in element.Attributes.ToList())
            {
                if (attribute.LocalName is not ("href" or "action" or "formaction") || !IsBlockedTarget(attribute.Value))
                {
                    continue;
                }

                if (attribute.LocalName is "action" or "formaction")
                {
                    attribute.Value = BlockedTarget;
                }
                else if (WithRecipientsAsParameter(attribute.Value) is { } rewritten)
                {
                    attribute.Value = rewritten;
                }
                else
                {
                    element.RemoveAttribute(attribute.NamespaceUri, attribute.LocalName);
                }

                found = true;
            }
        }

        return found ? document.DocumentElement.OuterHtml : html;
    }

    /// <summary>
    /// Determines whether following a target could hand .NET an address it cannot parse. A browser passes on the address
    /// in its own normalized form, or as written when it cannot parse it either, so both forms have to be readable. A
    /// host has to be a plain name or address, which is narrower than what either side accepts.
    /// </summary>
    /// <param name="value">The attribute value, entities already decoded.</param>
    /// <returns><see langword="true"/> when the target has to be removed.</returns>
    internal static bool IsUnreadableTarget(string value)
    {
        // The URL standard ignores surrounding control characters and spaces, and tabs and line breaks anywhere.
        var written = value.AsSpan().Trim(ControlsAndSpace).ToString();
        var target = written.Replace("\t", string.Empty).Replace("\n", string.Empty).Replace("\r", string.Empty);
        var prefix = SchemePrefix().Match(target);
        if (!prefix.Success)
        {
            // Relative to the document: a path is always fine, "//host" names a host of its own.
            return StartsWithTwoSlashes(target) && !IsReadableAuthority(target.TrimStart('/', '\\'));
        }

        var scheme = prefix.Value[..^1].ToLowerInvariant();
        var rest = target[prefix.Length..];
        if (scheme is "http" or "https" or "ws" or "wss" or "ftp")
        {
            // "http:page" and "http:/page" are paths of the document's own http base address.
            if (scheme == "http" && !StartsWithTwoSlashes(rest))
            {
                return false;
            }

            return !IsReadableAuthority(rest.TrimStart('/', '\\')) || !IsParsable(written);
        }

        if (scheme != "file" && rest.StartsWith("//", StringComparison.Ordinal)
            && rest.Length > 2 && rest[2] is not ('/' or '?' or '#') && !IsReadableAuthority(rest[2..]))
        {
            return true;
        }

        // Other addresses reach .NET with everything a URL may not contain percent-encoded.
        return !IsParsable(written)
            || !IsParsable(NotUrlCharacters().Replace(target, match => Uri.EscapeDataString(match.Value)));
    }

    /// <summary>
    /// Determines whether a target must not stay in a mail on macOS.
    /// </summary>
    /// <param name="value">The attribute value, entities already decoded.</param>
    /// <returns><see langword="true"/> when it is unreadable or leads to the document itself.</returns>
    private static bool IsBlockedTarget(string value)
    {
        return IsUnreadableTarget(value) || LeadsToTheDocument(value);
    }

    /// <summary>
    /// Determines whether a target, such as an empty one or <c>/</c>, resolves to the bare base address. The view cannot
    /// tell following it from loading the document, so it would try to load that address.
    /// </summary>
    /// <param name="value">The attribute value, entities already decoded.</param>
    /// <returns><see langword="true"/> when it does; an in-page anchor does not.</returns>
    internal static bool LeadsToTheDocument(string value)
    {
        var target = value.AsSpan().Trim(ControlsAndSpace).ToString()
            .Replace("\t", string.Empty).Replace("\n", string.Empty).Replace("\r", string.Empty)
            .Replace('\\', '/');
        if (target.Contains('#'))
        {
            return false;
        }

        // "http:" without two slashes is a path of the document's own address.
        if (target.StartsWith("http:", StringComparison.OrdinalIgnoreCase) && !StartsWithTwoSlashes(target[5..]))
        {
            target = target[5..];
        }

        return Uri.TryCreate(MacBaseAddress, target, out var resolved) && IsOwnNavigation(resolved, true);
    }

    /// <summary>
    /// The characters the URL standard strips from both ends of an address.
    /// </summary>
    private static readonly char[] ControlsAndSpace = [.. Enumerable.Range(0, ' ' + 1).Select(i => (char)i)];

    /// <summary>
    /// Moves the recipients of a <c>mailto:</c> address into its <c>to</c> parameter, percent-encoded, which .NET parses
    /// where it rejects for example a list of addresses as written.
    /// </summary>
    /// <param name="value">The unreadable target.</param>
    /// <returns>The rewritten address, or <see langword="null"/> when it is not a mail address or stays unreadable.</returns>
    private static string? WithRecipientsAsParameter(string value)
    {
        const string Scheme = "mailto:";
        var target = value.AsSpan().Trim(ControlsAndSpace).ToString();
        if (!target.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var parts = target[Scheme.Length..].Split('?', 2);
        if (parts[0].Length == 0)
        {
            return null;
        }

        var recipients = Uri.EscapeDataString(Uri.UnescapeDataString(parts[0]))
            .Replace("%40", "@", StringComparison.Ordinal)
            .Replace("%2C", ",", StringComparison.Ordinal);
        var rewritten = $"{Scheme}?to={recipients}{(parts.Length > 1 ? $"&{parts[1]}" : string.Empty)}";
        return IsUnreadableTarget(rewritten) ? null : rewritten;
    }

    /// <summary>
    /// Determines whether an element is an SVG animation that would give a link an unreadable target.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <returns><see langword="true"/> when the element has to be removed.</returns>
    private static bool IsUnreadableAnimation(IElement element)
    {
        if (element.LocalName is not ("set" or "animate")
            || element.GetAttribute("attributeName")?.Trim().EndsWith("href", StringComparison.OrdinalIgnoreCase) != true)
        {
            return false;
        }

        IEnumerable<string?> values =
        [
            element.GetAttribute("from"),
            element.GetAttribute("to"),
            element.GetAttribute("by"),
            .. element.GetAttribute("values")?.Split(';') ?? [],
        ];
        return values.Any(value => value is not null && IsBlockedTarget(value));
    }

    /// <summary>
    /// Determines whether the host and port at the start of a text are plain and readable.
    /// </summary>
    /// <param name="text">The address from its authority on.</param>
    /// <returns><see langword="true"/> for a name or IP address with an optional port that .NET parses.</returns>
    private static bool IsReadableAuthority(string text)
    {
        var end = text.AsSpan().IndexOfAny("/\\?#");
        var authority = end < 0 ? text : text[..end];
        var hostAndPort = authority[(authority.LastIndexOf('@') + 1)..];
        var match = HostAndPort().Match(hostAndPort);
        if (!match.Success)
        {
            return false;
        }

        var host = match.Groups["host"].Value;
        if (!System.Text.Ascii.IsValid(host))
        {
            if (host.Any(c => char.IsControl(c) || char.IsSeparator(c)
                || char.GetUnicodeCategory(c) == UnicodeCategory.Format))
            {
                return false;
            }

            string ascii;
            string normalized;
            try
            {
                var mapping = new IdnMapping();
                ascii = mapping.GetAscii(host);
                normalized = mapping.GetUnicode(ascii);
            }
            catch (ArgumentException)
            {
                // Not a valid international domain name.
                return false;
            }

            // Full-width punctuation turns into its ASCII form, which has to be as plain as a written one.
            if (!PlainHostName().IsMatch(ascii) || !IsParsable($"http://{ascii}/") || !HasOneDirectionPerLabel(normalized))
            {
                return false;
            }
        }

        return IsParsable($"http://{hostAndPort}/");
    }

    /// <summary>
    /// Determines whether a host with right-to-left letters keeps them in labels of their own. A browser refuses mixed
    /// labels (the bidi rule of IDNA), which <see cref="IdnMapping"/> accepts.
    /// </summary>
    /// <param name="host">The host name in its normalized Unicode form.</param>
    /// <returns><see langword="true"/> for a host without such letters, or one whose labels do not mix directions.</returns>
    private static bool HasOneDirectionPerLabel(string host)
    {
        return !host.Any(IsRightToLeft)
            || host.Split('.', StringSplitOptions.RemoveEmptyEntries).All(label =>
                !EndsWithHyphen(label) && (IsLeftToRightLabel(label) || IsRightToLeftLabel(label)));
    }

    /// <summary>
    /// Determines whether a label ends in a hyphen, vowel marks after it aside.
    /// </summary>
    /// <param name="label">The label.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    private static bool EndsWithHyphen(string label)
    {
        return label.LastOrDefault(c => char.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) == '-';
    }

    /// <summary>
    /// Determines whether a label of a host with right-to-left letters is a plain left-to-right one.
    /// </summary>
    /// <param name="label">The label.</param>
    /// <returns><see langword="true"/> for ASCII letters, digits and hyphens starting with a letter.</returns>
    private static bool IsLeftToRightLabel(string label)
    {
        return char.IsAsciiLetter(label[0]) && label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
    }

    /// <summary>
    /// Determines whether a label is a right-to-left one: it starts with such a letter and goes on with letters, marks,
    /// hyphens and either European or Arabic-Indic digits, not both.
    /// </summary>
    /// <param name="label">The label.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    private static bool IsRightToLeftLabel(string label)
    {
        return IsRightToLeft(label[0]) && char.IsLetter(label[0])
            && label.All(c => c == '-' || char.IsAsciiDigit(c)
                || (IsRightToLeft(c) && (char.IsLetterOrDigit(c)
                    || char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)))
            && !(label.Any(c => char.IsAsciiDigit(c) || c is >= '\u06F0' and <= '\u06F9')
                && label.Any(c => c is >= '\u0660' and <= '\u0669'));
    }

    /// <summary>
    /// Determines whether a character lies in the blocks of the right-to-left scripts (surrogates of the
    /// supplementary ones included).
    /// </summary>
    /// <param name="c">The character.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    private static bool IsRightToLeft(char c)
    {
        return c is (>= '\u0590' and <= '\u08FF') or (>= '\uFB1D' and <= '\uFDFF') or (>= '\uFE70' and <= '\uFEFE')
            or '\uD802' or '\uD803' or '\uD83A' or '\uD83B';
    }

    /// <summary>
    /// Determines whether a text starts with two slashes, which a browser reads the same in either direction.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    private static bool StartsWithTwoSlashes(string text)
    {
        return text is ['/' or '\\', '/' or '\\', ..];
    }

    /// <summary>
    /// Determines whether the constructor the web view adapter uses would accept an address.
    /// </summary>
    /// <param name="address">The address.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    private static bool IsParsable(string address)
    {
        return Uri.TryCreate(address, UriKind.Absolute, out _);
    }

    /// <summary>
    /// Matches any text that a target attribute, or an animation of one, cannot do without. Element and attribute
    /// names cannot be entity-encoded, so the text is enough.
    /// </summary>
    /// <returns>The compiled regex.</returns>
    [GeneratedRegex("href|action|attributename|<form", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 2000)]
    private static partial Regex TargetHint();

    /// <summary>
    /// Matches the scheme of an absolute address with its colon.
    /// </summary>
    /// <returns>The compiled regex.</returns>
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9+.-]*:", RegexOptions.None, matchTimeoutMilliseconds: 2000)]
    private static partial Regex SchemePrefix();

    /// <summary>
    /// Matches a bracketed IPv6 address or a host name of letters, digits, hyphens, underscores, dots and non-ASCII
    /// characters, each with an optional numeric port.
    /// </summary>
    /// <returns>The compiled regex.</returns>
    [GeneratedRegex(
        @"^(?<host>\[[0-9A-Fa-f:.]+\]|(?:[A-Za-z0-9._-]|[^\x00-\x7F])+)(?::[0-9]*)?\z",
        RegexOptions.None,
        matchTimeoutMilliseconds: 2000)]
    private static partial Regex HostAndPort();

    /// <summary>
    /// Matches a host name of ASCII letters, digits, hyphens, underscores and dots.
    /// </summary>
    /// <returns>The compiled regex.</returns>
    [GeneratedRegex(@"^[A-Za-z0-9._-]+\z", RegexOptions.None, matchTimeoutMilliseconds: 2000)]
    private static partial Regex PlainHostName();

    /// <summary>
    /// Matches a run of characters that a URL holds only percent-encoded.
    /// </summary>
    /// <returns>The compiled regex.</returns>
    [GeneratedRegex(@"[^A-Za-z0-9\-._~:/?#@!$&'()*+,;=%]+", RegexOptions.None, matchTimeoutMilliseconds: 2000)]
    private static partial Regex NotUrlCharacters();
}
