using System.Diagnostics.CodeAnalysis;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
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
    /// The base address of documents on macOS; see <see cref="BaseAddress"/>.
    /// </summary>
    private static readonly Uri MacBaseAddress = new("http://swiftlet.invalid/");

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
            + "<meta name=\"referrer\" content=\"no-referrer\">"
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
    /// <returns><see langword="true"/> for http, https and mailto links, except those into the base address of the view.</returns>
    public static bool IsExternalLink([NotNullWhen(true)] Uri? uri)
    {
        return uri is { IsAbsoluteUri: true }
            && !string.Equals(uri.Host, MacBaseAddress.Host, StringComparison.OrdinalIgnoreCase)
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
        // What a web view and the parser read differently is rewritten first, so that both see the same.
        html = SelectTag().Replace(DisarmShadowRoots(html), "<${end}div");
        if (!NavigationTagHint().IsMatch(html))
        {
            return html;
        }

        var document = ParseAsBody(html);
        var found = false;
        foreach (var element in document.QuerySelectorAll(
            "meta[http-equiv], meta[name], base, iframe, frame, object, embed, [referrerpolicy]").ToList())
        {
            if (element.HasAttribute("referrerpolicy"))
            {
                // It would override the policy of the document, which sends no referrer.
                element.RemoveAttribute("referrerpolicy");
                found = true;
            }

            switch (element.LocalName)
            {
                case "object":
                    // The content of an object is what shows in its place, and an unclosed one holds the rest of the mail.
                    foreach (var parameter in element.Children.Where(child => child.LocalName == "param").ToList())
                    {
                        parameter.Remove();
                    }

                    element.Replace([.. element.ChildNodes]);
                    found = true;
                    break;
                case "base" or "iframe" or "frame" or "embed":
                case "meta" when Is(element, "http-equiv", "refresh") || Is(element, "name", "referrer"):
                    element.Remove();
                    found = true;
                    break;
            }
        }

        return found ? document.DocumentElement.OuterHtml : html;

        static bool Is(IElement element, string attribute, string value)
        {
            return string.Equals(element.GetAttribute(attribute)?.Trim(), value, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Parses a mail body where the web view reads it: inside the <c>body</c> of the document <see cref="Build"/> writes.
    /// Parsed on its own, a leading <c>frameset</c> would make the parser drop everything that follows, which the web view
    /// ignores in a body. The web view has scripting enabled, which decides how it reads <c>noscript</c>.
    /// </summary>
    /// <param name="html">The HTML body.</param>
    /// <returns>The parsed document.</returns>
    private static IHtmlDocument ParseAsBody(string html)
    {
        return new HtmlParser(new HtmlParserOptions { IsScripting = true })
            .ParseDocument("<!DOCTYPE html><html><head></head><body>" + html);
    }

    /// <summary>
    /// Renames the <c>shadowrootmode</c> attribute of template tags. A declarative shadow root would hide its content
    /// from the checks here, and mail has no use for one: without the attribute it stays an inert template. Only the
    /// attribute is touched, so the same word in text or in a link stays.
    /// </summary>
    /// <param name="html">The HTML body.</param>
    /// <returns>The HTML without declarative shadow roots.</returns>
    private static string DisarmShadowRoots(string html)
    {
        const string Attribute = "shadowrootmode";
        if (!html.Contains(Attribute, StringComparison.OrdinalIgnoreCase))
        {
            return html;
        }

        var positions = TemplateTag().Matches(html)
            .SelectMany(match => match.Groups["name"].Captures)
            .Where(name => string.Equals(name.Value, Attribute, StringComparison.OrdinalIgnoreCase))
            .Select(name => name.Index)
            .Distinct()
            .OrderDescending();
        foreach (var position in positions)
        {
            html = html.Remove(position, Attribute.Length).Insert(position, "data-inert");
        }

        return html;
    }

    /// <summary>
    /// Gets the base address a document is loaded against. On macOS the platform adapter would otherwise use
    /// <c>http://localhost:12345/</c> and report every load as a navigation to it; the reserved <c>.invalid</c> domain
    /// never resolves and no mail has a reason to link to it. An opaque base such as <c>about:blank</c> cannot be used:
    /// the adapter throws on the address a relative link then produces.
    /// </summary>
    /// <param name="isMacOS">Whether the application runs on macOS; the other platforms get no base address.</param>
    /// <returns>The base address, or <see langword="null"/>.</returns>
    public static Uri? BaseAddress(bool isMacOS)
    {
        return isMacOS ? MacBaseAddress : null;
    }

    /// <summary>
    /// Determines whether a navigation is the web view's own doing rather than a link of the mail: the load of a
    /// document against <see cref="BaseAddress"/>, or an in-page anchor of it. Both stay inside the loaded document and
    /// must be neither cancelled nor opened externally. It does not depend on how many loads were started, because
    /// loads that follow each other at once each report a navigation.
    /// </summary>
    /// <param name="uri">The target of the navigation.</param>
    /// <param name="isMacOS">Whether the application runs on macOS; nothing is accepted elsewhere.</param>
    /// <returns><see langword="true"/> when the navigation belongs to the loaded document.</returns>
    public static bool IsOwnNavigation(Uri? uri, bool isMacOS)
    {
        return isMacOS
            && uri is { IsAbsoluteUri: true, Scheme: "http", IsDefaultPort: true, AbsolutePath: "/" }
            && string.Equals(uri.Host, MacBaseAddress.Host, StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrEmpty(uri.UserInfo)
            && string.IsNullOrEmpty(uri.Query);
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
    /// Matches the start of a <c>select</c> tag. Newer web views keep links and other elements inside one, which the
    /// parser drops, so they would never be checked; a mail has no working use for the control and gets a <c>div</c>.
    /// </summary>
    /// <returns>The compiled regex.</returns>
    [GeneratedRegex(@"<(?<end>/?)select(?=[\s/>])", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 2000)]
    private static partial Regex SelectTag();

    /// <summary>
    /// Matches each template start tag, read as the HTML tokenizer reads it, capturing its attribute names. It matches
    /// without consuming, so that a tag written in a comment cannot swallow a real one that follows.
    /// </summary>
    /// <returns>The compiled regex.</returns>
    [GeneratedRegex(
        @"(?=<template(?=[\s/>])(?>[\s/]+|(?<name>[^\s/>][^\s/>=]*)(?>\s*=\s*(?>""[^""]*""|'[^']*'|[^\s""'>][^\s>]*))?)*>)",
        RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: 2000)]
    private static partial Regex TemplateTag();

    /// <summary>
    /// Matches the start of a tag that <see cref="RemoveNavigationTags"/> may have to remove.
    /// </summary>
    /// <returns>The compiled regex.</returns>
    [GeneratedRegex(
        "<(meta|base|iframe|frame|object|embed)|referrerpolicy",
        RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: 2000)]
    private static partial Regex NavigationTagHint();
}
