using AwesomeAssertions;
using Swiftlet.Application.Abstractions;
using Swiftlet.Desktop.Formatting;
using Swiftlet.Desktop.Html;
using Swiftlet.Desktop.ViewModels.Compose;
using Swiftlet.Domain.Folders;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests for formatting helpers and compose templates.
/// </summary>
public class HelperTests
{
    /// <summary>
    /// Verifies byte counts are formatted with the largest sensible unit.
    /// </summary>
    /// <param name="bytes">The size in bytes.</param>
    /// <param name="expected">The expected text.</param>
    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1024, "1 KB")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(5L * 1024 * 1024, "5 MB")]
    [InlineData(-5, "0 B")]
    public void Format_Bytes_ReturnsHumanReadableSize(long bytes, string expected)
    {
        FileSizeFormatter.Format(bytes).Should().Be(expected);
    }

    /// <summary>
    /// Verifies the HTML preview carries a policy that blocks scripts and remote content.
    /// </summary>
    [Fact]
    public void Build_Html_AddsRestrictiveContentSecurityPolicy()
    {
        var document = HtmlPreviewFile.Build("<p>Hi</p><img src=\"https://tracker.example/p.gif\">");

        document.Should().Contain("Content-Security-Policy").And.Contain("default-src 'none'").And.Contain("<p>Hi</p>");
        document.IndexOf("Content-Security-Policy", StringComparison.Ordinal)
            .Should().BeLessThan(document.IndexOf("<p>Hi</p>", StringComparison.Ordinal));
    }

    /// <summary>
    /// Verifies the embedded-view document blocks scripts and remote content, is UTF-8 and keeps the body after the policy.
    /// </summary>
    [Fact]
    public void Build_MailDocument_AddsPolicyCharsetAndStyleBeforeBody()
    {
        var document = HtmlMailDocument.Build("<p>Hi</p><script>alert(1)</script>");

        document.Should().Contain("<meta charset=\"utf-8\">")
            .And.Contain("default-src 'none'")
            .And.Contain("img-src data:")
            .And.Contain("<style>")
            .And.Contain("<p>Hi</p>");
        document.IndexOf("Content-Security-Policy", StringComparison.Ordinal)
            .Should().BeLessThan(document.IndexOf("<p>Hi</p>", StringComparison.Ordinal));
    }

    /// <summary>
    /// Verifies only web and mail links may be opened outside the embedded view.
    /// </summary>
    /// <param name="uri">The link target.</param>
    /// <param name="expected">Whether the link may leave the view.</param>
    [Theory]
    [InlineData("https://example.com/a", true)]
    [InlineData("http://example.com", true)]
    [InlineData("mailto:a@example.com", true)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("about:blank", false)]
    [InlineData("data:text/html,hi", false)]
    public void IsExternalLink_Scheme_AllowsOnlyWebAndMail(string uri, bool expected)
    {
        HtmlMailDocument.IsExternalLink(new Uri(uri)).Should().Be(expected);
    }

    /// <summary>
    /// Verifies only the base address of the view and its anchors count as the document's own, and only on macOS.
    /// </summary>
    /// <param name="uri">The navigation target.</param>
    /// <param name="isMacOS">Whether the application runs on macOS.</param>
    /// <param name="expected">Whether the navigation belongs to the document.</param>
    [Theory]
    [InlineData("http://swiftlet.invalid/", true, true)]
    [InlineData("http://swiftlet.invalid/#top", true, true)]
    [InlineData("http://swiftlet.invalid/", false, false)]
    [InlineData("http://swiftlet.invalid/x", true, false)]
    [InlineData("http://swiftlet.invalid/?a=1", true, false)]
    [InlineData("http://u@swiftlet.invalid/", true, false)]
    [InlineData("http://swiftlet.invalid:8080/", true, false)]
    [InlineData("https://swiftlet.invalid/", true, false)]
    [InlineData("http://localhost:12345/", true, false)]
    [InlineData("mailto:a@example.com", true, false)]
    public void IsOwnNavigation_Address_AcceptsOnlyTheBaseOfTheView(string uri, bool isMacOS, bool expected)
    {
        var result = HtmlMailDocument.IsOwnNavigation(new Uri(uri), isMacOS);

        result.Should().Be(expected);
    }

    /// <summary>
    /// Verifies every one of several loads that follow each other at once is recognised, not just the first.
    /// </summary>
    [Fact]
    public void IsOwnNavigation_RepeatedBaseNavigation_IsAcceptedEveryTime()
    {
        var uri = HtmlMailDocument.BaseAddress(isMacOS: true);

        HtmlMailDocument.IsOwnNavigation(uri, true).Should().BeTrue();
        HtmlMailDocument.IsOwnNavigation(uri, true).Should().BeTrue();
    }

    /// <summary>
    /// Verifies a missing navigation target is not the document's own.
    /// </summary>
    [Fact]
    public void IsOwnNavigation_Null_ReturnsFalse()
    {
        HtmlMailDocument.IsOwnNavigation(null, true).Should().BeFalse();
    }

    /// <summary>
    /// Verifies only macOS loads documents against a base address.
    /// </summary>
    [Fact]
    public void BaseAddress_OtherPlatform_ReturnsNull()
    {
        HtmlMailDocument.BaseAddress(isMacOS: false).Should().BeNull();
    }

    /// <summary>
    /// Verifies a relative link of a mail, which resolves against the base address, is cancelled and never opened.
    /// </summary>
    [Fact]
    public void IsExternalLink_IntoTheBaseAddress_IsCancelledNotOpened()
    {
        var uri = new Uri("http://swiftlet.invalid/foo");

        HtmlMailDocument.IsExternalLink(uri).Should().BeFalse();
        HtmlMailDocument.IsForeignNavigation(uri).Should().BeTrue();
    }

    /// <summary>
    /// Verifies tags that would make the view navigate by themselves are removed.
    /// </summary>
    /// <param name="tag">The markup around the foreign address.</param>
    [Theory]
    [InlineData("<iframe src=\"https://evil.example/\"></iframe>")]
    [InlineData("<IFRAME src=\"https://evil.example/\"></IFRAME>")]
    [InlineData("<object data=\"https://evil.example/\"></object>")]
    [InlineData("<embed src=\"https://evil.example/\">")]
    [InlineData("<noscript><p title=\"</noscript><iframe src=https://evil.example/>\">")]
    public void RemoveNavigationTags_EmbeddingTag_IsRemoved(string tag)
    {
        var result = HtmlMailDocument.RemoveNavigationTags("<p>hi</p>" + tag);

        result.Should().Contain("<p>hi</p>").And.NotContain("<iframe src=\"https").And.NotContain("<object").And.NotContain("<embed");
    }

    /// <summary>
    /// Verifies a leading frameset, which the web view ignores inside a body, hides nothing from the checks.
    /// </summary>
    [Fact]
    public void Sanitizers_LeadingFrameset_StillSeeTheRest()
    {
        const string Html = "<frameset></frameset><meta http-equiv=refresh content=\"0;url=https://evil.example/\">"
            + "<iframe src=\"https://evil.example/\"></iframe><a href=\"http://[bad\">x</a>";

        var result = HtmlMailDocument.RemoveUnreadableTargets(HtmlMailDocument.RemoveNavigationTags(Html), true);

        result.Should().NotContain("evil.example").And.NotContain("[bad").And.Contain(">x</a>");
    }

    /// <summary>
    /// Verifies a link inside a select, which newer web views keep although the parser drops it, is still checked.
    /// </summary>
    [Fact]
    public void Sanitizers_LinkInsideSelect_IsChecked()
    {
        const string Html = "<SELECT name=a><a href=\"http://[bad\">x</a></SELECT>";

        var result = HtmlMailDocument.RemoveUnreadableTargets(HtmlMailDocument.RemoveNavigationTags(Html), true);

        result.Should().NotContain("[bad").And.NotContainEquivalentOf("<select").And.Contain("<a>x</a>");
    }

    /// <summary>
    /// Verifies removing an object keeps what shows in its place, and everything an unclosed one holds.
    /// </summary>
    [Fact]
    public void RemoveNavigationTags_Object_KeepsItsContent()
    {
        var result = HtmlMailDocument.RemoveNavigationTags(
            "<p>before</p><object data=\"https://evil.example/\"><param name=\"a\"><p>fallback</p><p>rest</p>");

        result.Should().Contain("<p>before</p><p>fallback</p><p>rest</p>")
            .And.NotContain("<object").And.NotContain("<param");
    }

    /// <summary>
    /// Verifies only the attribute of a template is renamed, not the same word in text or addresses.
    /// </summary>
    [Fact]
    public void RemoveNavigationTags_ShadowRootModeInTextAndLinks_Stays()
    {
        const string Html = "<a href=\"https://example.com/template#shadowrootmode\">shadowrootmode</a>";

        HtmlMailDocument.RemoveNavigationTags(Html).Should().Be(Html);
    }

    /// <summary>
    /// Verifies a shadow root is disarmed however its tag is written.
    /// </summary>
    /// <param name="html">The template tag.</param>
    [Theory]
    [InlineData("<template title=\">\" shadowrootmode=open>")]
    [InlineData("<template/shadowrootmode='open'>")]
    [InlineData("<template a=\"1\"SHADOWROOTMODE=open>")]
    [InlineData("<!-- <template x=\" --><template shadowrootmode=open>\">")]
    public void RemoveNavigationTags_ShadowRootTagVariants_AreDisarmed(string html)
    {
        HtmlMailDocument.RemoveNavigationTags(html).Should().NotContainEquivalentOf("shadowrootmode");
    }

    /// <summary>
    /// Verifies a mail cannot keep a referrer policy of its own, and the document sends none.
    /// </summary>
    [Fact]
    public void Build_ReferrerPolicies_SendNoReferrer()
    {
        var document = HtmlMailDocument.Build(
            "<meta name=\"Referrer\" content=\"unsafe-url\"><img referrerpolicy=\"unsafe-url\" src=\"https://example.com/a.png\">",
            allowRemoteImages: true);

        document.Should().Contain("<meta name=\"referrer\" content=\"no-referrer\">").And.NotContain("unsafe-url");
    }

    /// <summary>
    /// Verifies targets that resolve to the document itself are recognised, and others are not.
    /// </summary>
    /// <param name="target">The attribute value.</param>
    /// <param name="expected">Whether it leads to the document.</param>
    [Theory]
    [InlineData("", true)]
    [InlineData("/", true)]
    [InlineData(".", true)]
    [InlineData(" ./ ", true)]
    [InlineData("\\", true)]
    [InlineData("http:", true)]
    [InlineData("http://swiftlet.invalid", true)]
    [InlineData("#top", false)]
    [InlineData("/#top", false)]
    [InlineData("page", false)]
    [InlineData("?a=1", false)]
    [InlineData("https://example.com/", false)]
    [InlineData("mailto:a@example.com", false)]
    public void LeadsToTheDocument_Target_IsRecognised(string target, bool expected)
    {
        HtmlMailDocument.LeadsToTheDocument(target).Should().Be(expected);
    }

    /// <summary>
    /// Verifies links and forms that would load the document's own address are disarmed, on macOS only.
    /// </summary>
    [Fact]
    public void RemoveUnreadableTargets_TargetsOfTheDocument_AreDisarmed()
    {
        const string Html = "<a href=\"/\">x</a><form method=post><button>go</button></form><form action=\"\"></form>";

        var result = HtmlMailDocument.RemoveUnreadableTargets(Html, true);

        result.Should().Contain("<a>x</a>").And.Contain("action=\"blocked:\"").And.NotContain("action=\"\"");
        HtmlMailDocument.RemoveUnreadableTargets(Html, false).Should().BeSameAs(Html);
    }

    /// <summary>
    /// Verifies a declarative shadow root, whose content would load although no query finds it, is left as an inert template.
    /// </summary>
    [Fact]
    public void RemoveNavigationTags_DeclarativeShadowRoot_BecomesInert()
    {
        const string Html = "<div><template SHADOWROOTMODE=\"open\"><iframe src=\"https://evil.example/\"></iframe></template></div>";

        var result = HtmlMailDocument.RemoveNavigationTags(Html);

        result.Should().NotContainEquivalentOf("shadowrootmode").And.Contain("<template data-inert=\"open\">");
    }

    /// <summary>
    /// Verifies only the web view's own data / about addresses and the links handed to the system are exempt from blocking.
    /// </summary>
    /// <param name="uri">The navigation target.</param>
    /// <param name="expected">Whether the navigation must be cancelled without opening it elsewhere.</param>
    [Theory]
    [InlineData("file:///C:/Users/me/secret.html", true)]
    [InlineData("ftp://example.com/a", true)]
    [InlineData("ms-msdt:/id", true)]
    [InlineData("javascript:alert(1)", true)]
    [InlineData("data:text/html,hi", false)]
    [InlineData("about:blank", false)]
    [InlineData("https://example.com", false)]
    [InlineData("mailto:a@example.com", false)]
    public void IsForeignNavigation_Scheme_BlocksEverythingButOwnLoadAndLinks(string uri, bool expected)
    {
        HtmlMailDocument.IsForeignNavigation(new Uri(uri)).Should().Be(expected);
    }

    /// <summary>
    /// Verifies a missing navigation target is not blocked.
    /// </summary>
    [Fact]
    public void IsForeignNavigation_Null_ReturnsFalse()
    {
        HtmlMailDocument.IsForeignNavigation(null).Should().BeFalse();
    }

    /// <summary>
    /// Verifies a meta refresh or base tag is removed, however its attribute is written, so a mail cannot move the view on by itself.
    /// </summary>
    /// <param name="html">The mail body.</param>
    [Theory]
    [InlineData("<meta http-equiv=\"refresh\" content=\"0;url=https://evil.example/\"><p>hi</p>")]
    [InlineData("<META HTTP-EQUIV=' Refresh ' CONTENT='0;url=mailto:a@b.c'><p>hi</p>")]
    [InlineData("<meta http-equiv=\"re&#102;resh\" content=\"0;url=https://evil.example/\"><p>hi</p>")]
    [InlineData("<base href=\"https://evil.example/\"><p>hi</p>")]
    public void Build_NavigationTag_IsRemoved(string html)
    {
        var document = HtmlMailDocument.Build(html);

        document.Should().NotContainEquivalentOf("evil.example").And.NotContainEquivalentOf("mailto:a@b.c");
        document.Should().Contain("<p>hi</p>");
    }

    /// <summary>
    /// Verifies harmless meta tags and plain mail are returned unchanged.
    /// </summary>
    [Fact]
    public void RemoveNavigationTags_HarmlessMeta_ReturnsInputUnchanged()
    {
        const string Html = "<meta http-equiv=\"Content-Type\" content=\"text/html; charset=utf-8\"><p>hi</p>";

        HtmlMailDocument.RemoveNavigationTags(Html).Should().BeSameAs(Html);
        HtmlMailDocument.RemoveNavigationTags("<p>plain</p>").Should().Be("<p>plain</p>");
    }

    /// <summary>
    /// Verifies targets the macOS web view adapter cannot turn into a <see cref="Uri"/> are found.
    /// </summary>
    /// <param name="target">The attribute value.</param>
    [Theory]
    [InlineData("http://[bad")]
    [InlineData("  HTTP://A B/")]
    [InlineData("http://%%%/")]
    [InlineData("http://h:99999/")]
    [InlineData("http://h:abc/")]
    [InlineData("http://")]
    [InlineData("http://a..b/")]
    [InlineData("http://user@[bad")]
    [InlineData("https:[bad")]
    [InlineData("//[bad")]
    [InlineData("\\/[bad")]
    [InlineData("http:\\\\[bad")]
    [InlineData("ht\ntp://[bad")]
    [InlineData("ws://[bad")]
    [InlineData("file://[bad")]
    [InlineData("custom://a b")]
    [InlineData("mailto:a@[bad")]
    [InlineData("mailto:%%%")]
    [InlineData("c:\\x")]
    [InlineData("https://a\u200db.com/")]
    [InlineData("https://a\u3002\u3002b.com/")]
    [InlineData("https://a\uff1cb.com/")]
    [InlineData("https://a\u05d0.com/")]
    [InlineData("//c\uff1a")]
    [InlineData("https://\u05d0-\u05b0.com/")]
    [InlineData("https://\u06271\u0661.com/")]
    public void IsUnreadableTarget_AddressDotNetRejects_ReturnsTrue(string target)
    {
        HtmlMailDocument.IsUnreadableTarget(target).Should().BeTrue();
    }

    /// <summary>
    /// Verifies ordinary link targets, international domain names included, are left alone.
    /// </summary>
    /// <param name="target">The attribute value.</param>
    [Theory]
    [InlineData("")]
    [InlineData("#top")]
    [InlineData("page.html?q=[x]")]
    [InlineData("/root/path")]
    [InlineData("http:[page")]
    [InlineData("https://example.com/a b?c=d e#f")]
    [InlineData("  https://example.com/pad  ")]
    [InlineData("https://example.com/\nwrapped")]
    [InlineData("https://user:pw@example.com:8443/[x]|{y}")]
    [InlineData("http://[2001:db8::1]:8080/")]
    [InlineData("//cdn.example.com/x")]
    [InlineData("https://b\u00fccher.example/")]
    [InlineData("https://\u4f8b\u5b50.\u6d4b\u8bd5/\u8def\u5f84")]
    [InlineData("https://www.\u05d3\u05d5\u05d2\u05de\u05d4.co.il/")]
    [InlineData("mailto:a@example.com?subject=Hello%20world&body=100% sure")]
    [InlineData("tel:+86 138 0000 0000")]
    [InlineData("cid:image001@01D.example")]
    [InlineData("https://\u0645\u062a\u062c\u0631-\u0627\u0644\u0643\u062a\u0628.com/")]
    [InlineData("https://\u05d3\u05d5\u05d2\u05de\u05d41.co.il/")]
    public void IsUnreadableTarget_OrdinaryAddress_ReturnsFalse(string target)
    {
        HtmlMailDocument.IsUnreadableTarget(target).Should().BeFalse();
    }

    /// <summary>
    /// Verifies an unreadable link target is taken away from every element that can be clicked, the text staying.
    /// </summary>
    /// <param name="html">The mail body.</param>
    [Theory]
    [InlineData("<a href=\"http://[bad\">x</a>")]
    [InlineData("<a href=\"http://&#91;bad\">x</a>")]
    [InlineData("<map name=m><area href=\"http://[bad\"></map>x")]
    [InlineData("<svg><a href=\"http://[bad\"><text>x</text></a></svg>")]
    [InlineData("<svg><a xlink:href=\"http://[bad\"><text>x</text></a></svg>")]
    [InlineData("<svg><a href=\"#a\"><set attributeName=\"href\" to=\"http://[bad\"/><text>x</text></a></svg>")]
    [InlineData("<svg><a><animate attributeName=\"xlink:href\" values=\"#a;http://[bad\"/><text>x</text></a></svg>")]
    [InlineData("<math><mi href=\"http://[bad\">x</mi></math>")]
    public void RemoveUnreadableTargets_UnreadableTarget_IsRemoved(string html)
    {
        var result = HtmlMailDocument.RemoveUnreadableTargets(html, true);

        result.Should().NotContain("[bad").And.Contain("x");
    }

    /// <summary>
    /// Verifies an unreadable form target is replaced, so that the form does not submit anywhere else instead.
    /// </summary>
    /// <param name="html">The mail body.</param>
    [Theory]
    [InlineData("<form action=\"http://[bad\"><input type=submit></form>")]
    [InlineData("<form action=\"https://example.com/\"><button formaction=\"http://[bad\">x</button></form>")]
    public void RemoveUnreadableTargets_UnreadableFormTarget_IsBlocked(string html)
    {
        var result = HtmlMailDocument.RemoveUnreadableTargets(html, true);

        result.Should().NotContain("[bad").And.Contain("=\"blocked:\"");
        HtmlMailDocument.IsForeignNavigation(new Uri("blocked:")).Should().BeTrue();
    }

    /// <summary>
    /// Verifies only the unreadable link of a mail loses its target.
    /// </summary>
    [Fact]
    public void RemoveUnreadableTargets_UnreadableAndOrdinaryLink_KeepsOrdinaryLink()
    {
        var document = HtmlMailDocument.RemoveUnreadableTargets(
            "<a href=\"https://example.com/\">ok</a><a href=\"http://[bad\">bad</a>",
            true);

        document.Should().Contain("<a href=\"https://example.com/\">ok</a><a>bad</a>");
    }

    /// <summary>
    /// Verifies mail without unreadable targets is not serialized again.
    /// </summary>
    [Fact]
    public void RemoveUnreadableTargets_NothingUnreadable_ReturnsInputUnchanged()
    {
        const string Html = "<A HREF='https://example.com/'>x</A><form action=/s></form><a href=#top>up</a>";

        HtmlMailDocument.RemoveUnreadableTargets(Html, true).Should().BeSameAs(Html);
    }

    /// <summary>
    /// Verifies nothing is changed where the web view adapter does not throw.
    /// </summary>
    [Fact]
    public void RemoveUnreadableTargets_NotMacOS_ReturnsInputUnchanged()
    {
        const string Html = "<a href=\"http://[bad\">x</a>";

        HtmlMailDocument.RemoveUnreadableTargets(Html, false).Should().BeSameAs(Html);
    }

    /// <summary>
    /// Verifies a mail address .NET cannot parse as written keeps working with its recipients moved into a parameter.
    /// </summary>
    /// <param name="target">The written address.</param>
    /// <param name="expected">The rewritten one.</param>
    [Theory]
    [InlineData("mailto:a@x.com,b@y.com?subject=hi", "mailto:?to=a@x.com,b@y.com&amp;subject=hi")]
    [InlineData("MAILTO:a@x.com,b@y.com", "mailto:?to=a@x.com,b@y.com")]
    public void RemoveUnreadableTargets_MailtoList_IsRewritten(string target, string expected)
    {
        var result = HtmlMailDocument.RemoveUnreadableTargets($"<a href=\"{target}\">x</a>", true);

        result.Should().Contain($"<a href=\"{expected}\">x</a>");
    }

    /// <summary>
    /// Verifies what would hide a target from the check is gone from the built document: frames with their own
    /// document, shadow roots, embedded objects, and a refresh behind a <c>noscript</c> element.
    /// </summary>
    /// <param name="html">The mail body.</param>
    [Theory]
    [InlineData("<iframe srcdoc=\"<a href='http://[bad'>x</a>\"></iframe>")]
    [InlineData("<div><template shadowrootmode=\"open\"><a href=\"#\">x</a></template></div>")]
    [InlineData("<object data=\"http://[bad\"></object>")]
    [InlineData("<embed src=\"http://[bad\">")]
    [InlineData("<noscript><style></noscript><meta http-equiv=\"refresh\" content=\"0;url=http://[bad\">")]
    public void Build_HiddenOrLoadingTarget_IsNeutralised(string html)
    {
        var document = HtmlMailDocument.Build(html);

        document.Should().NotContain("<iframe")
            .And.NotContain("shadowrootmode")
            .And.NotContain("<object")
            .And.NotContain("<embed")
            .And.NotContain("url=http");
    }

    /// <summary>
    /// Verifies a missing link target is not external.
    /// </summary>
    [Fact]
    public void IsExternalLink_Null_ReturnsFalse()
    {
        HtmlMailDocument.IsExternalLink(null).Should().BeFalse();
    }

    /// <summary>
    /// Verifies remote images stay blocked by default and are allowed only for images when requested; scripts never are.
    /// </summary>
    [Fact]
    public void Build_RemoteImagesFlag_ChangesOnlyTheImagePolicy()
    {
        var blocked = HtmlMailDocument.Build("<p>x</p>");
        var allowed = HtmlMailDocument.Build("<p>x</p>", allowRemoteImages: true);

        blocked.Should().Contain("img-src data:;").And.NotContain("https:");
        allowed.Should().Contain("img-src data: https: http:").And.Contain("default-src 'none'").And.NotContain("script-src");
    }

    /// <summary>
    /// Verifies remote image references are detected in their different spellings.
    /// </summary>
    /// <param name="html">The HTML body.</param>
    [Theory]
    [InlineData("<img src=\"https://x.example/a.png\">")]
    [InlineData("<img alt=\"a\" src='http://x.example/a.png'>")]
    [InlineData("<IMG SRC=https://x.example/a.png>")]
    [InlineData("<td background=\"https://x.example/bg.png\">")]
    [InlineData("<div style=\"background:url(https://x.example/bg.png)\">")]
    [InlineData("<div style=\"background:url( 'http://x.example/bg.png' )\">")]
    public void HasRemoteImages_RemoteReference_ReturnsTrue(string html)
    {
        HtmlMailDocument.HasRemoteImages(html).Should().BeTrue();
    }

    /// <summary>
    /// Verifies local, embedded and missing image references are not reported as remote.
    /// </summary>
    /// <param name="html">The HTML body.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("<p>text only</p>")]
    [InlineData("<img src=\"cid:logo\">")]
    [InlineData("<img src=\"data:image/png;base64,AAAA\">")]
    [InlineData("<img src=\"images/a.png\">")]
    [InlineData("<a href=\"https://x.example\">link</a>")]
    public void HasRemoteImages_NoRemoteImage_ReturnsFalse(string? html)
    {
        HtmlMailDocument.HasRemoteImages(html).Should().BeFalse();
    }

    /// <summary>
    /// Verifies embedded images replace their cid references with data URIs of the right type, in any spelling.
    /// </summary>
    [Fact]
    public void Build_InlineImages_ReplacesCidReferencesWithDataUris()
    {
        var images = new Dictionary<string, InlineImage>
        {
            ["logo@example.com"] = new("image/png", new byte[] { 1, 2, 3 }),
            ["photo"] = new("image/jpeg", new byte[] { 4 }),
        };
        const string html = "<img src=\"cid:LOGO@example.com\"><img src=\"cid:photo\"><img src=\"cid:unknown\"><img src='cid:%70hoto'>";

        var document = HtmlMailDocument.Build(html, inlineImages: images);

        document.Should().Contain("src=\"data:image/png;base64,AQID\"")
            .And.Contain("src=\"data:image/jpeg;base64,BA==\"")
            .And.Contain("src=\"cid:unknown\"")
            .And.Contain("src='data:image/jpeg;base64,BA=='");
    }

    /// <summary>
    /// Verifies a light document, the default, carries no color filter.
    /// </summary>
    [Fact]
    public void Build_Light_AddsNoColorFilter()
    {
        var document = HtmlMailDocument.Build("<p>x</p>");

        document.Should().Be(HtmlMailDocument.Build("<p>x</p>", dark: false)).And.NotContain("filter:");
    }

    /// <summary>
    /// Verifies a dark document inverts the page, restores the pictures and keeps the restrictive policy.
    /// </summary>
    [Fact]
    public void Build_Dark_InvertsThePageAndRestoresPictures()
    {
        var document = HtmlMailDocument.Build("<p>x</p>", dark: true);

        document.Should().Contain($"html{{min-height:100%;background:{HtmlMailDocument.DarkPageColor}!important}}")
            .And.Contain("body{min-height:100vh;box-sizing:border-box;background:#e1e1e1;filter:invert(1) hue-rotate(180deg)!important}")
            .And.Contain("img,video,svg{filter:invert(1) hue-rotate(180deg)!important}")
            .And.Contain("default-src 'none'; img-src data:;")
            .And.Contain("<p>x</p>");
    }

    /// <summary>
    /// Verifies reply and forward subjects are not prefixed twice.
    /// </summary>
    /// <param name="subject">The original subject.</param>
    /// <param name="replySubject">The expected reply subject.</param>
    /// <param name="forwardSubject">The expected forward subject.</param>
    [Theory]
    [InlineData("Plan", "Re: Plan", "Fwd: Plan")]
    [InlineData("Re: Plan", "Re: Plan", "Fwd: Re: Plan")]
    [InlineData("RE: Plan", "RE: Plan", "Fwd: RE: Plan")]
    [InlineData("Fwd: Plan", "Re: Fwd: Plan", "Fwd: Plan")]
    [InlineData("", "Re:", "Fwd:")]
    public void Templates_Subjects_AvoidDuplicatePrefixes(string subject, string replySubject, string forwardSubject)
    {
        var account = TestData.Account();
        var message = TestData.Message(account, TestData.Folder(account, "INBOX", FolderRole.Inbox), 1, subject);

        ComposeTemplates.Reply(message, TestLocalizer.Chinese()).Subject.Should().Be(replySubject);
        ComposeTemplates.Forward(message, TestLocalizer.Chinese()).Subject.Should().Be(forwardSubject);
    }

    /// <summary>
    /// Verifies every line of the original is quoted in a reply and the account is preserved.
    /// </summary>
    [Fact]
    public void Reply_MultilineBody_QuotesEveryLine()
    {
        var account = TestData.Account();
        var message = TestData.Message(account, TestData.Folder(account, "INBOX", FolderRole.Inbox), 1);

        var request = ComposeTemplates.Reply(message, TestLocalizer.Chinese());

        request.Body.Should().Contain("> line one").And.Contain("> line two").And.Contain("Alice <alice@example.com>");
        request.AccountId.Should().Be(account.Id);
    }
}
