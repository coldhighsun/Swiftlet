using System.Diagnostics.CodeAnalysis;
using AngleSharp.Html.Parser;
using System.Text.RegularExpressions;
using Swiftlet.Application.Abstractions;
using Swiftlet.Application.Queries;

namespace Swiftlet.Desktop.Html;

/// <summary>
/// Prepares HTML mail bodies for the embedded web view and decides which links may leave it.
/// </summary>
public static partial class HtmlMailDocument
{
    /// <summary>
    /// A Content-Security-Policy that blocks scripts, remote images, frames and network requests.
    /// </summary>
    private const string Policy = "default-src 'none'; img-src data:; style-src 'unsafe-inline'";

    /// <summary>
    /// The same policy with remote images allowed; scripts, frames and every other request stay blocked.
    /// </summary>
    private const string PolicyWithRemoteImages = "default-src 'none'; img-src data: https: http:; style-src 'unsafe-inline'";

    /// <summary>
    /// The base style: a white page (mail is written for a light background; a dark view inverts it afterwards),
    /// wrapping long words and scaled images.
    /// </summary>
    private const string BaseStyle =
        "html{color-scheme:light}body{margin:0;padding:8px;background:#fff;color:#000;"
        + "font-family:'Segoe UI',system-ui,-apple-system,sans-serif;font-size:14px;overflow-wrap:anywhere}"
        + "img{max-width:100%;height:auto}";

    /// <summary>
    /// The color of the page behind a mail shown dark. It equals the light gray of <see cref="DarkStyle"/> after inversion.
    /// </summary>
    public const string DarkPageColor = "#1e1e1e";

    /// <summary>
    /// Turns the colors of an element around: light becomes dark, while the hues stay roughly what they were.
    /// </summary>
    private const string Inversion = "filter:invert(1) hue-rotate(180deg)!important";

    /// <summary>
    /// Added after <see cref="BaseStyle"/> to show a mail dark. The body is inverted with whatever colors the mail
    /// brings, and pictures are inverted once more so that they look as sent. The page itself is not filtered, because
    /// browser engines differ in whether a filter on the root element covers its background.
    /// </summary>
    private const string DarkStyle =
        "html{min-height:100%;background:" + DarkPageColor + "!important}"
        + "body{min-height:100vh;box-sizing:border-box;background:#e1e1e1;" + Inversion + "}"
        + "img,video,svg{" + Inversion + "}";

    /// <summary>
    /// Wraps an HTML body in a complete document with the restrictive policy and the base style.
    /// </summary>
    /// <param name="html">The HTML body of the message.</param>
    /// <param name="allowRemoteImages">Whether images may be loaded from the web (this tells the sender the mail was opened).</param>
    /// <param name="inlineImages">The images embedded in the message, keyed by normalized content identifier, or <see langword="null"/>.</param>
    /// <param name="dark">Whether the mail is shown light on dark instead of in its own colors.</param>
    /// <returns>A complete HTML document.</returns>
    public static string Build(
        string html,
        bool allowRemoteImages = false,
        IReadOnlyDictionary<string, InlineImage>? inlineImages = null,
        bool dark = false)
    {
        ArgumentNullException.ThrowIfNull(html);
        var body = inlineImages is { Count: > 0 } ? ReplaceInlineImages(html, inlineImages) : html;
        body = RemoveUnreadableTargets(RemoveNavigationTags(body), OperatingSystem.IsMacOS());
        return "<!DOCTYPE html><html><head><meta charset=\"utf-8\">"
            + $"<meta http-equiv=\"Content-Security-Policy\" content=\"{(allowRemoteImages ? PolicyWithRemoteImages : Policy)}\">"
            + "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">"
            + $"<style>{BaseStyle}{(dark ? DarkStyle : string.Empty)}</style></head><body>{body}</body></html>";
    }

    /// <summary>
    /// Determines whether an HTML body loads images from the web (images, <c>background</c> attributes or CSS <c>url()</c>).
    /// </summary>
    /// <param name="html">The HTML body, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if remote images are referenced.</returns>
    public static bool HasRemoteImages(string? html)
    {
        return !string.IsNullOrEmpty(html) && RemoteImageReference().IsMatch(html);
    }

    /// <summary>
    /// Determines whether a link clicked in a mail may be handed to the system (web and mail links only).
    /// </summary>
    /// <param name="uri">The target of the link.</param>
    /// <returns><see langword="true"/> for http, https and mailto links.</returns>
    public static bool IsExternalLink([NotNullWhen(true)] Uri? uri)
    {
        return uri is { IsAbsoluteUri: true }
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeMailto);
    }

    /// <summary>
    /// Determines whether a navigation leads somewhere the mail view must never load: every protocol except the
    /// <c>data:</c> and <c>about:</c> addresses the view uses for the loaded document and its in-page anchors.
    /// </summary>
    /// <param name="uri">The target of the navigation, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the navigation has to be cancelled.</returns>
    public static bool IsForeignNavigation(Uri? uri)
    {
        return uri is { IsAbsoluteUri: true }
            && uri.Scheme != "data"
            && uri.Scheme != "about"
            && !IsExternalLink(uri);
    }

    /// <summary>
    /// Removes the tags that make the view navigate without a click, which would open the target in the system browser
    /// as soon as the mail is shown: <c>meta http-equiv="refresh"</c>, frames and embedded objects (the web view reports
    /// their loads as navigations although the policy blocks them), and <c>base</c>, which redirects every relative
    /// link. The check parses only when such a tag may be present, and the result is serialized only when one was
    /// removed, so ordinary mail is left byte for byte as it was.
    /// </summary>
    /// <param name="html">The HTML body.</param>
    /// <returns>The HTML without those tags.</returns>
    internal static string RemoveNavigationTags(string html)
    {
        // A declarative shadow root would hide tags from the check below, and mail has no use for one: without the
        // attribute it stays an inert template. An attribute name cannot be entity-encoded, so the text is enough.
        html = html.Replace("shadowrootmode", "data-inert", StringComparison.OrdinalIgnoreCase);
        if (!NavigationTagHint().IsMatch(html))
        {
            return html;
        }

        // The parser decodes attribute values like a browser, so an entity-encoded "refresh" is found as well. The web
        // view has scripting enabled, which decides how it reads "noscript"; the parser has to read it the same way.
        var document = new HtmlParser(new HtmlParserOptions { IsScripting = true }).ParseDocument(html);
        var found = false;
        foreach (var element in document.QuerySelectorAll(
            "meta[http-equiv], base, iframe, frame, object, embed").ToList())
        {
            if (element.LocalName != "meta"
                || string.Equals(element.GetAttribute("http-equiv")?.Trim(), "refresh", StringComparison.OrdinalIgnoreCase))
            {
                element.Remove();
                found = true;
            }
        }

        return found ? document.DocumentElement.OuterHtml : html;
    }

    /// <summary>
    /// Determines whether a navigation is the web view's own doing rather than a link of the mail. On macOS the platform
    /// adapter loads a string against the base address <c>http://localhost:12345/</c> when none is given and reports that
    /// as a navigation; clicking an in-page anchor then goes to the same address with a fragment. Both stay inside the
    /// loaded document and must be neither cancelled nor opened externally. The base address itself is accepted only
    /// once per load the view started (<paramref name="loadPending"/>), so a mail link to it is still treated as a link.
    /// </summary>
    /// <param name="uri">The target of the navigation.</param>
    /// <param name="isMacOS">Whether the application runs on macOS; nothing is accepted elsewhere.</param>
    /// <param name="loadPending">Whether the view has started a document load whose base-address navigation is still expected; cleared when it is consumed.</param>
    /// <returns><see langword="true"/> when the navigation belongs to the loaded document.</returns>
    public static bool IsOwnNavigation(Uri? uri, bool isMacOS, ref bool loadPending)
    {
        if (!isMacOS
            || uri is not { IsAbsoluteUri: true, Scheme: "http", Port: 12345, AbsolutePath: "/" }
            || !string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(uri.Fragment))
        {
            return true;
        }

        if (loadPending)
        {
            loadPending = false;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Replaces <c>cid:</c> references with data URIs of the downloaded images.
    /// </summary>
    /// <param name="html">The HTML body.</param>
    /// <param name="images">The downloaded images.</param>
    /// <returns>The rewritten HTML; references without a downloaded image are left unchanged.</returns>
    private static string ReplaceInlineImages(string html, IReadOnlyDictionary<string, InlineImage> images)
    {
        return InlineImageReferences.Replace(
            html,
            id => images.TryGetValue(id, out var image)
                ? $"data:{image.ContentType};base64,{Convert.ToBase64String(image.Content.Span)}"
                : null);
    }

    /// <summary>
    /// Matches an <c>img</c> source, a <c>background</c> attribute or a CSS <c>url()</c> that points at http or https.
    /// </summary>
    /// <returns>The compiled regex.</returns>
    [GeneratedRegex(
        @"<img\b[^>]*?\bsrc\s*=\s*[""']?\s*https?://|\bbackground\s*=\s*[""']?\s*https?://|url\(\s*[""']?\s*https?://",
        RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: 2000)]
    private static partial Regex RemoteImageReference();

    /// <summary>
    /// Matches the start of a tag that <see cref="RemoveNavigationTags"/> may have to remove.
    /// </summary>
    /// <returns>The compiled regex.</returns>
    [GeneratedRegex(
        "<(meta|base|iframe|frame|object|embed)",
        RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: 2000)]
    private static partial Regex NavigationTagHint();
}
