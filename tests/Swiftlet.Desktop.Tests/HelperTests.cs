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
    /// Verifies the adapter's base address is accepted once per started load, and anchors of it always, on macOS only.
    /// </summary>
    /// <param name="uri">The navigation target.</param>
    /// <param name="isMacOS">Whether the application runs on macOS.</param>
    /// <param name="loadPending">Whether a load was started.</param>
    /// <param name="expected">Whether the navigation belongs to the loaded document.</param>
    [Theory]
    [InlineData("http://localhost:12345/", true, true, true)]
    [InlineData("http://LOCALHOST:12345", true, true, true)]
    [InlineData("http://localhost:12345/#top", true, false, true)]
    [InlineData("http://localhost:12345/", true, false, false)]
    [InlineData("http://localhost:12345/", false, true, false)]
    [InlineData("http://localhost:12345/#top", false, false, false)]
    [InlineData("http://127.0.0.1:12345/", true, true, false)]
    [InlineData("http://u@localhost:12345/", true, true, false)]
    [InlineData("http://localhost:12345/?a=1", true, true, false)]
    [InlineData("http://localhost:12345/x", true, true, false)]
    [InlineData("http://localhost:8080/", true, true, false)]
    [InlineData("https://localhost:12345/", true, true, false)]
    [InlineData("mailto:a@example.com", true, true, false)]
    public void IsOwnNavigation_Address_AcceptsOnlyTheAdapterBase(string uri, bool isMacOS, bool loadPending, bool expected)
    {
        var result = HtmlMailDocument.IsOwnNavigation(new Uri(uri), isMacOS, ref loadPending);

        result.Should().Be(expected);
    }

    /// <summary>
    /// Verifies the base address is accepted only for the first navigation after a load was started.
    /// </summary>
    [Fact]
    public void IsOwnNavigation_SecondBaseNavigation_IsRefused()
    {
        var loadPending = true;
        var uri = new Uri("http://localhost:12345/");

        var first = HtmlMailDocument.IsOwnNavigation(uri, true, ref loadPending);
        var second = HtmlMailDocument.IsOwnNavigation(uri, true, ref loadPending);

        first.Should().BeTrue();
        second.Should().BeFalse();
        loadPending.Should().BeFalse();
    }

    /// <summary>
    /// Verifies a missing navigation target is not the document's own.
    /// </summary>
    [Fact]
    public void IsOwnNavigation_Null_ReturnsFalse()
    {
        var loadPending = true;

        HtmlMailDocument.IsOwnNavigation(null, true, ref loadPending).Should().BeFalse();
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
