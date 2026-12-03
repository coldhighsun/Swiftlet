using AwesomeAssertions;
using Mediator;
using Swiftlet.Application.Sending;
using Swiftlet.Desktop.Controls;
using Swiftlet.Desktop.Services;
using Swiftlet.Desktop.ViewModels.Compose;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests for writing and sending a message as HTML.
/// </summary>
public class ComposeHtmlTests
{
    /// <summary>
    /// Creates a compose view model for a new message to a fixed recipient.
    /// </summary>
    /// <param name="dispatcher">The dispatcher.</param>
    /// <returns>The view model.</returns>
    private static ComposeViewModel CreateCompose(FakeDispatcher dispatcher)
    {
        var account = TestData.Account();
        var viewModel = new ComposeViewModel(
            dispatcher,
            new FakeDialogService(),
            TestLocalizer.Chinese(),
            [account],
            new ComposeRequest(ComposeMode.New, account.Id, string.Empty, string.Empty, string.Empty, null));
        viewModel.To = "a@x.com";
        return viewModel;
    }

    /// <summary>
    /// Verifies a new message starts as plain text, without the formatting buttons.
    /// </summary>
    [Fact]
    public void FormatAsHtml_NewMessage_IsPlainTextWithoutFormatting()
    {
        var viewModel = CreateCompose(new FakeDispatcher());

        viewModel.FormatAsHtml.Should().BeFalse();
        viewModel.CanFormat.Should().BeFalse();
    }

    /// <summary>
    /// Verifies a message is plain text only unless the user chooses HTML.
    /// </summary>
    [Fact]
    public async Task SendCommand_PlainText_SendsPlainTextOnly()
    {
        var dispatcher = new FakeDispatcher();
        dispatcher.On<SendMessageCommand>(_ => Unit.Value);
        var viewModel = CreateCompose(dispatcher);
        viewModel.Body = "**not bold**";

        await viewModel.SendCommand.ExecuteAsync(null);

        var message = dispatcher.Sent<SendMessageCommand>().Should().ContainSingle().Subject.Message;
        message.HtmlBody.Should().BeNull();
        message.TextBody.Should().Be("**not bold**");
    }

    /// <summary>
    /// Verifies HTML mode sends what the editor holds, with the editor's text as the plain alternative.
    /// </summary>
    [Fact]
    public async Task SendCommand_Html_SendsEditorContentAndItsText()
    {
        var dispatcher = new FakeDispatcher();
        dispatcher.On<SendMessageCommand>(_ => Unit.Value);
        var viewModel = CreateCompose(dispatcher);
        viewModel.FormatAsHtml = true;
        viewModel.ReadEditorAsync = () => Task.FromResult<HtmlEditorContent?>(new HtmlEditorContent("Hello <b>world</b>", "Hello world"));

        await viewModel.SendCommand.ExecuteAsync(null);

        var message = dispatcher.Sent<SendMessageCommand>().Should().ContainSingle().Subject.Message;
        message.HtmlBody.Should().StartWith("<!DOCTYPE html>").And.Contain("<body><div style=\"white-space:pre-wrap\">Hello <b>world</b></div></body>");
        message.TextBody.Should().Be("Hello world");
    }

    /// <summary>
    /// Verifies HTML mode still sends when the editor cannot be read, using the text typed before.
    /// </summary>
    [Fact]
    public async Task SendCommand_HtmlEditorUnavailable_SendsTypedText()
    {
        var dispatcher = new FakeDispatcher();
        dispatcher.On<SendMessageCommand>(_ => Unit.Value);
        var viewModel = CreateCompose(dispatcher);
        viewModel.Body = "a < b";
        viewModel.FormatAsHtml = true;

        await viewModel.SendCommand.ExecuteAsync(null);

        var message = dispatcher.Sent<SendMessageCommand>().Should().ContainSingle().Subject.Message;
        message.HtmlBody.Should().Contain("a &lt; b");
        message.TextBody.Should().Be("a < b");
    }

    /// <summary>
    /// Verifies the formatting buttons follow the mode and the editor starts with the typed text.
    /// </summary>
    [Fact]
    public void FormatAsHtml_Chosen_EnablesFormattingAndStartsEditorWithText()
    {
        var viewModel = CreateCompose(new FakeDispatcher());
        viewModel.Body = "one\n> quoted";

        viewModel.FormatAsHtml = true;

        viewModel.CanFormat.Should().BeTrue();
        viewModel.EditorHtml.Should().Be("one<blockquote>quoted</blockquote>");
    }

    /// <summary>
    /// Verifies going back to plain text keeps the text of the editor.
    /// </summary>
    [Fact]
    public async Task FormatAsHtml_SwitchedBack_TakesTextFromEditor()
    {
        var viewModel = CreateCompose(new FakeDispatcher());
        viewModel.FormatAsHtml = true;
        viewModel.ReadEditorAsync = () => Task.FromResult<HtmlEditorContent?>(new HtmlEditorContent("<b>typed</b>", "typed"));

        viewModel.FormatAsHtml = false;
        await Task.Yield();

        viewModel.Body.Should().Be("typed");
        viewModel.CanFormat.Should().BeFalse();
    }

    /// <summary>
    /// Verifies switching to plain text and back restores the formatting the editor held.
    /// </summary>
    [Fact]
    public async Task FormatAsHtml_RoundTrip_KeepsFormatting()
    {
        var viewModel = CreateCompose(new FakeDispatcher());
        viewModel.FormatAsHtml = true;
        viewModel.ReadEditorAsync = () => Task.FromResult<HtmlEditorContent?>(new HtmlEditorContent("a <b>x</b>", "a x"));

        viewModel.FormatAsHtml = false;
        await Task.Yield();
        viewModel.FormatAsHtml = true;

        viewModel.Body.Should().Be("a x");
        viewModel.EditorHtml.Should().Be("a <b>x</b>");
    }

    /// <summary>
    /// Verifies text changed while in plain text starts the editor from that text, because the formatting cannot be kept.
    /// </summary>
    [Fact]
    public async Task FormatAsHtml_RoundTripAfterEditingPlainText_RebuildsFromText()
    {
        var viewModel = CreateCompose(new FakeDispatcher());
        viewModel.FormatAsHtml = true;
        viewModel.ReadEditorAsync = () => Task.FromResult<HtmlEditorContent?>(new HtmlEditorContent("a <b>x</b>", "a x"));
        viewModel.FormatAsHtml = false;
        await Task.Yield();

        viewModel.Body = "a x and more";
        viewModel.FormatAsHtml = true;

        viewModel.EditorHtml.Should().Be("a x and more");
    }

    /// <summary>
    /// Verifies switching back to HTML before the editor was read leaves the editor and the text alone.
    /// </summary>
    [Fact]
    public async Task FormatAsHtml_SwitchedBackBeforeReadFinished_KeepsEditorAndText()
    {
        var viewModel = CreateCompose(new FakeDispatcher());
        viewModel.Body = "plain";
        viewModel.FormatAsHtml = true;
        var editorHtml = viewModel.EditorHtml;
        var pending = new TaskCompletionSource<HtmlEditorContent?>();
        viewModel.ReadEditorAsync = () => pending.Task;

        viewModel.FormatAsHtml = false;
        viewModel.FormatAsHtml = true;
        pending.SetResult(new HtmlEditorContent("<b>other</b>", "other"));
        await Task.Yield();

        viewModel.EditorHtml.Should().Be(editorHtml);
        viewModel.Body.Should().Be("plain");
    }

    /// <summary>
    /// Verifies choosing HTML again gives the editor a new request even when its HTML is the same, so stale text is replaced.
    /// </summary>
    [Fact]
    public async Task FormatAsHtml_ChosenAgainWithSameHtml_MakesDistinctRequest()
    {
        var viewModel = CreateCompose(new FakeDispatcher());
        viewModel.FormatAsHtml = true;
        var first = viewModel.EditorRequest;
        viewModel.ReadEditorAsync = () => Task.FromResult<HtmlEditorContent?>(new HtmlEditorContent(first!.Html, string.Empty));

        viewModel.FormatAsHtml = false;
        await Task.Yield();
        viewModel.FormatAsHtml = true;

        viewModel.EditorRequest.Should().NotBe(first);
        viewModel.EditorRequest!.Html.Should().Be(first!.Html);
    }

    /// <summary>
    /// Verifies an editor that cannot be read stops the switch to plain text and keeps the typed text in the editor.
    /// </summary>
    [Fact]
    public async Task FormatAsHtml_SwitchBackWhenEditorUnreadable_StaysInHtmlWithError()
    {
        var viewModel = CreateCompose(new FakeDispatcher());
        viewModel.Body = "kept";
        viewModel.FormatAsHtml = true;
        var request = viewModel.EditorRequest;
        viewModel.ReadEditorAsync = () => throw new InvalidOperationException("gone");

        viewModel.FormatAsHtml = false;
        await Task.Yield();

        viewModel.FormatAsHtml.Should().BeTrue();
        viewModel.EditorRequest.Should().Be(request);
        viewModel.Body.Should().Be("kept");
        viewModel.ErrorMessage.Should().NotBeEmpty();
        viewModel.IsTakingText.Should().BeFalse();
    }

    /// <summary>
    /// Verifies a failing editor read stops sending instead of sending the starting text.
    /// </summary>
    [Fact]
    public async Task SendCommand_HtmlEditorReadFails_SendsNothingAndShowsError()
    {
        var dispatcher = new FakeDispatcher();
        dispatcher.On<SendMessageCommand>(_ => Unit.Value);
        var viewModel = CreateCompose(dispatcher);
        viewModel.FormatAsHtml = true;
        viewModel.ReadEditorAsync = () => throw new InvalidOperationException("gone");

        await viewModel.SendCommand.ExecuteAsync(null);

        dispatcher.Sent<SendMessageCommand>().Should().BeEmpty();
        viewModel.ErrorMessage.Should().NotBeEmpty();
    }

    /// <summary>
    /// Verifies sending while the switch to plain text is still reading the editor sends the text it takes over.
    /// </summary>
    [Fact]
    public async Task SendCommand_WhileTakingText_SendsTakenText()
    {
        var dispatcher = new FakeDispatcher();
        dispatcher.On<SendMessageCommand>(_ => Unit.Value);
        var viewModel = CreateCompose(dispatcher);
        viewModel.FormatAsHtml = true;
        var pending = new TaskCompletionSource<HtmlEditorContent?>();
        viewModel.ReadEditorAsync = () => pending.Task;
        viewModel.FormatAsHtml = false;
        viewModel.CanUseAssist.Should().BeFalse();

        var send = viewModel.SendCommand.ExecuteAsync(null);
        pending.SetResult(new HtmlEditorContent("<b>typed</b>", "typed"));
        await send;

        var message = dispatcher.Sent<SendMessageCommand>().Should().ContainSingle().Subject.Message;
        message.HtmlBody.Should().BeNull();
        message.TextBody.Should().Be("typed");
        viewModel.CanUseAssist.Should().BeTrue();
    }

    /// <summary>
    /// Verifies plain text is escaped and quoted runs become quotations.
    /// </summary>
    /// <param name="text">The plain text.</param>
    /// <param name="expected">The expected HTML.</param>
    [Theory]
    [InlineData("", "")]
    [InlineData("a < b & c", "a &lt; b &amp; c")]
    [InlineData("one\ntwo", "one<br>two")]
    [InlineData("one\r\ntwo", "one<br>two")]
    [InlineData("hi\n\n> a\n> b\nbye", "hi<br><blockquote>a<br>b</blockquote>bye")]
    [InlineData("> only", "<blockquote>only</blockquote>")]
    public void FromPlainText_Text_BecomesHtml(string text, string expected)
    {
        PlainTextHtml.FromPlainText(text).Should().Be(expected);
    }

    /// <summary>
    /// Verifies the answer of the editor page is read in both forms a web view can return it.
    /// </summary>
    /// <param name="raw">The raw script result.</param>
    [Theory]
    [InlineData("{\"html\":\"<b>x</b>\",\"text\":\"x\"}")]
    [InlineData("\"{\\\"html\\\":\\\"<b>x</b>\\\",\\\"text\\\":\\\"x\\\"}\"")]
    public void Parse_PageAnswer_ReadsHtmlAndText(string raw)
    {
        var content = HtmlEditorContent.Parse(raw);

        content.Should().Be(new HtmlEditorContent("<b>x</b>", "x"));
    }

    /// <summary>
    /// Verifies an answer that is not the page's content is rejected instead of throwing.
    /// </summary>
    /// <param name="raw">The raw script result.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("not json")]
    [InlineData("{\"html\":1}")]
    public void Parse_Other_ReturnsNull(string? raw)
    {
        HtmlEditorContent.Parse(raw).Should().BeNull();
    }

    /// <summary>
    /// Verifies a command runs as a script literal.
    /// </summary>
    [Fact]
    public void BuildCommandScript_Command_IsCallWithLiteral()
    {
        HtmlEditorView.BuildCommandScript("bold").Should().Be("swiftletExec(\"bold\");");
    }

    /// <summary>
    /// Verifies the dark page differs from the light one only by its class, and the theme script follows the mode.
    /// </summary>
    [Fact]
    public void BuildPage_Dark_AddsClassAndThemeScriptTogglesIt()
    {
        HtmlEditorView.BuildPage("x", dark: true).Should().Contain("<html class=\"dark\">");
        HtmlEditorView.BuildPage("x").Should().Contain("<html>").And.NotContain("class=\"dark\"");
        HtmlEditorView.BuildThemeScript(true).Should().Be("document.documentElement.classList.toggle('dark',true);");
        HtmlEditorView.BuildThemeScript(false).Should().Be("document.documentElement.classList.toggle('dark',false);");
    }

    /// <summary>
    /// Verifies the editor page sets colors only through its stylesheet, so the content that is sent carries none.
    /// </summary>
    [Fact]
    public void BuildPage_Content_CarriesNoInlineColors()
    {
        var page = HtmlEditorView.BuildPage("<b>x</b>", dark: true);
        var start = page.IndexOf("contenteditable", StringComparison.Ordinal);
        var editable = page[start..page.IndexOf("</div>", start, StringComparison.Ordinal)];

        editable.Should().NotContain("style=").And.NotContain("color");
    }

    /// <summary>
    /// Verifies the editor page carries the content and allows no scripts but its own.
    /// </summary>
    [Fact]
    public void BuildPage_Content_IsInsideEditableBlockUnderStrictPolicy()
    {
        var page = HtmlEditorView.BuildPage("<b>hi</b>");

        page.Should().Contain("contenteditable=\"true\"><b>hi</b></div>");
        page.Should().Contain("default-src 'none'").And.NotContain("http-equiv=\"refresh\"");
    }
}
