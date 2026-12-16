using System.Runtime.CompilerServices;
using System.Threading.Channels;
using AwesomeAssertions;
using Swiftlet.Application.Ai;
using Swiftlet.Application.Messages;
using Swiftlet.Desktop.Services;
using Swiftlet.Desktop.ViewModels.Ai;
using Swiftlet.Domain.Folders;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests <see cref="AiAssistViewModel"/>.
/// </summary>
public sealed class AiAssistViewModelTests
{
    /// <summary>
    /// The dispatcher.
    /// </summary>
    private readonly FakeDispatcher _dispatcher = new();

    /// <summary>
    /// The dialogs.
    /// </summary>
    private readonly FakeDialogService _dialogs = new();

    /// <summary>
    /// The settings.
    /// </summary>
    private readonly DisabledAiSettings _settings = new();

    /// <summary>
    /// The shown message.
    /// </summary>
    private readonly MailMessage _message;

    /// <summary>
    /// Another message.
    /// </summary>
    private readonly MailMessage _other;

    /// <summary>
    /// A third message.
    /// </summary>
    private readonly MailMessage _third;

    /// <summary>
    /// Initializes a new instance of the <see cref="AiAssistViewModelTests"/> class with AI ready.
    /// </summary>
    public AiAssistViewModelTests()
    {
        var account = TestData.Account();
        var inbox = TestData.Folder(account, "INBOX", FolderRole.Inbox);
        _message = TestData.Message(account, inbox, 1, "one");
        _other = TestData.Message(account, inbox, 2, "two");
        _third = TestData.Message(account, inbox, 3, "three");
        _settings.SetAi(Ready());
    }

    /// <summary>
    /// The actions need AI to be ready and a message, and follow a change of the settings.
    /// </summary>
    [Fact]
    public void SummarizeCommand_SettingsAndSelection_DecideAvailability()
    {
        var viewModel = Create();
        viewModel.SummarizeCommand.CanExecute(null).Should().BeFalse("no message is shown");

        viewModel.Show(_message);
        viewModel.SummarizeCommand.CanExecute(null).Should().BeTrue();

        _settings.SetAi(_settings.Ai with { Assignments = _settings.Ai.Assignments with { Translation = null } });
        viewModel.CanTranslate.Should().BeFalse();
        viewModel.TranslateCommand.CanExecute(null).Should().BeFalse();
        viewModel.CanSummarize.Should().BeTrue("each action has its own service");
        viewModel.SummarizeCommand.CanExecute(null).Should().BeTrue();
        viewModel.CanClassify.Should().BeTrue();
    }

    /// <summary>
    /// An open panel closes only when its own action loses its service.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task AiChanged_OpenSummary_ClosesOnlyWhenSummarizingIsUnassigned()
    {
        Answer(new AiOutput(AiOutputKind.Text, "answer"));
        var viewModel = Create();
        viewModel.Show(_message);
        viewModel.SummarizeCommand.Execute(null);
        await viewModel.Running;

        _settings.SetAi(_settings.Ai with { Assignments = _settings.Ai.Assignments with { Translation = null } });
        viewModel.IsOpen.Should().BeTrue();

        _settings.SetAi(_settings.Ai with { Assignments = _settings.Ai.Assignments with { Summary = null } });
        viewModel.IsOpen.Should().BeFalse();
    }

    /// <summary>
    /// The answer appears in the panel as it arrives, in the language of the interface.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SummarizeCommand_Answer_ShowsItAndTheNotices()
    {
        Answer(
            new AiOutput(AiOutputKind.InputTruncated),
            new AiOutput(AiOutputKind.Text, "Hel"),
            new AiOutput(AiOutputKind.Text, "lo"));
        var viewModel = Create();
        viewModel.Show(_message);

        viewModel.SummarizeCommand.Execute(null);
        await viewModel.Running;

        viewModel.IsOpen.Should().BeTrue();
        viewModel.Title.Should().Be("Summary");
        viewModel.Text.Should().Be("Hello");
        viewModel.IsRunning.Should().BeFalse();
        viewModel.NoticeText.Should().Be("The message is long: only its beginning was sent.");
        viewModel.ErrorText.Should().BeNull();
        _dispatcher.Sent<SummarizeMessageQuery>().Should().ContainSingle().Which.Should().Be(
            new SummarizeMessageQuery(_message.AccountId, _message.Id, AiLanguage.English));
    }

    /// <summary>
    /// Choosing the other language asks again, and generating again ignores the kept answer.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task LanguageAndRegenerate_OpenPanel_AskAgain()
    {
        _dispatcher.OnStream<TranslateMessageQuery, AiOutput>((_, token) =>
            Parts([new AiOutput(AiOutputKind.Text, "x")], token));
        var viewModel = Create();
        viewModel.Show(_message);
        viewModel.TranslateCommand.Execute(null);

        viewModel.IsChinese = true;
        await viewModel.Running;
        viewModel.RegenerateCommand.Execute(null);
        await viewModel.Running;

        _dispatcher.Sent<TranslateMessageQuery>().Select(q => (q.Language, q.Fresh)).Should().Equal(
            (AiLanguage.English, false),
            (AiLanguage.SimplifiedChinese, false),
            (AiLanguage.SimplifiedChinese, true));
    }

    /// <summary>
    /// A translated HTML message takes the place of the body, the button switches to the original and back, and the
    /// progress and the untranslated parts are reported.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_HtmlResult_ShowsHtmlAndTogglesOriginal()
    {
        _dispatcher.OnStream<TranslateMessageQuery, AiOutput>((_, token) =>
            Parts(
                [
                    new AiOutput(AiOutputKind.Text, "你好"),
                    new AiOutput(AiOutputKind.Progress, Done: 1, Total: 2),
                    new AiOutput(AiOutputKind.Html, "<p>你好</p>"),
                    new AiOutput(AiOutputKind.PartlyTranslated, Done: 1),
                ],
                token));
        var viewModel = Create();
        viewModel.Show(_message);

        viewModel.TranslateCommand.Execute(null);
        await viewModel.Running;

        viewModel.ResultHtml.Should().Be("<p>你好</p>");
        viewModel.ResultMessageId.Should().Be(_message.Id);
        viewModel.ShowsHtmlResult.Should().BeTrue();
        viewModel.ShowsTextResult.Should().BeFalse();
        viewModel.ProgressText.Should().Contain("1").And.Contain("2");
        viewModel.NoticeText.Should().Contain("1");
        viewModel.ToggleOriginalCommand.Execute(null);
        viewModel.ShowOriginal.Should().BeTrue();
        viewModel.ShowsHtmlResult.Should().BeFalse();
        viewModel.ShowsTextResult.Should().BeFalse();
        viewModel.ToggleOriginalCommand.Execute(null);
        viewModel.ShowsHtmlResult.Should().BeTrue();
        viewModel.CloseCommand.Execute(null);
        viewModel.ResultHtml.Should().BeNull();
        viewModel.ResultMessageId.Should().BeNull();
        viewModel.ShowsHtmlResult.Should().BeFalse();
    }

    /// <summary>
    /// The message stays on screen until the first text arrives, and a failure without text keeps it there.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Summarize_BeforeTheFirstText_KeepsTheMessageShown()
    {
        var source = Channel.CreateUnbounded<AiOutput>();
        _dispatcher.OnStream<SummarizeMessageQuery, AiOutput>((_, token) => source.Reader.ReadAllAsync(token));
        var viewModel = Create();
        viewModel.Show(_message);

        viewModel.SummarizeCommand.Execute(null);

        viewModel.IsOpen.Should().BeTrue();
        viewModel.ShowsTextResult.Should().BeFalse("nothing has arrived yet");
        await source.Writer.WriteAsync(new AiOutput(AiOutputKind.Text, "part"), TestContext.Current.CancellationToken);
        while (!viewModel.HasText)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(5), TestContext.Current.CancellationToken);
        }

        viewModel.ShowsTextResult.Should().BeTrue();
        source.Writer.TryComplete();
        await viewModel.Running;
        viewModel.ShowsTextResult.Should().BeTrue();
    }

    /// <summary>
    /// The button that shows the original is disabled until the answer is complete, and after a stop it works.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ToggleOriginal_WhileRunning_IsDisabledUntilTheAnswerIsComplete()
    {
        var source = Channel.CreateUnbounded<AiOutput>();
        _dispatcher.OnStream<SummarizeMessageQuery, AiOutput>((_, token) => source.Reader.ReadAllAsync(token));
        var viewModel = Create();
        viewModel.Show(_message);

        viewModel.SummarizeCommand.Execute(null);
        viewModel.ToggleOriginalCommand.CanExecute(null).Should().BeFalse("nothing has arrived");
        await source.Writer.WriteAsync(new AiOutput(AiOutputKind.Text, "part"), TestContext.Current.CancellationToken);
        while (!viewModel.HasText)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(5), TestContext.Current.CancellationToken);
        }

        viewModel.ToggleOriginalCommand.CanExecute(null).Should().BeFalse("the answer is still being written");
        source.Writer.TryComplete();
        await viewModel.Running;
        viewModel.ToggleOriginalCommand.CanExecute(null).Should().BeTrue();
    }

    /// <summary>
    /// A stopped answer can be compared with the message.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ToggleOriginal_AfterStop_IsEnabled()
    {
        var (viewModel, source, _) = await StartPendingAsync();
        viewModel.ToggleOriginalCommand.CanExecute(null).Should().BeFalse();

        viewModel.StopCommand.Execute(null);
        await viewModel.Running;

        viewModel.ToggleOriginalCommand.CanExecute(null).Should().BeTrue();
        source.Writer.TryComplete();
    }

    /// <summary>
    /// A failure with no text leaves the message shown, and the problem is told in the panel.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Summarize_FailureWithoutText_KeepsTheMessageShown()
    {
        _dispatcher.OnStream<SummarizeMessageQuery, AiOutput>((_, _) => throw new AiException(AiFailure.Network));
        var viewModel = Create();
        viewModel.Show(_message);

        viewModel.SummarizeCommand.Execute(null);
        await viewModel.Running;

        viewModel.ErrorText.Should().NotBeNull();
        viewModel.ShowsTextResult.Should().BeFalse();
    }

    /// <summary>
    /// The reason the service gave is shown below the description of the failure.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Summarize_Refused_ShowsTheReasonOfTheService()
    {
        _dispatcher.OnStream<SummarizeMessageQuery, AiOutput>(
            (_, _) => throw new AiException(AiFailure.Rejected, 400) { Detail = "context too small" });
        var viewModel = Create();
        viewModel.Show(_message);

        viewModel.SummarizeCommand.Execute(null);
        await viewModel.Running;

        viewModel.ErrorText.Should().EndWith("\nHTTP 400: context too small");
    }

    /// <summary>
    /// While a translation by pieces runs, the message stays shown although its text arrives; the translated message
    /// replaces it only when it is complete.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_ByPieces_KeepsTheMessageUntilTheHtmlArrives()
    {
        var source = Channel.CreateUnbounded<AiOutput>();
        _dispatcher.OnStream<TranslateMessageQuery, AiOutput>((_, token) => source.Reader.ReadAllAsync(token));
        var viewModel = Create();
        viewModel.Show(_message);
        viewModel.TranslateCommand.Execute(null);

        await source.Writer.WriteAsync(new AiOutput(AiOutputKind.Progress, Done: 0, Total: 2), TestContext.Current.CancellationToken);
        await source.Writer.WriteAsync(new AiOutput(AiOutputKind.Text, "你好"), TestContext.Current.CancellationToken);
        while (!viewModel.HasText)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(5), TestContext.Current.CancellationToken);
        }

        viewModel.ShowsTextResult.Should().BeFalse();
        viewModel.ShowsHtmlResult.Should().BeFalse();
        await source.Writer.WriteAsync(new AiOutput(AiOutputKind.Html, "<p>你好</p>"), TestContext.Current.CancellationToken);
        source.Writer.TryComplete();
        await viewModel.Running;

        viewModel.ShowsHtmlResult.Should().BeTrue();
        viewModel.ShowsTextResult.Should().BeFalse();
    }

    /// <summary>
    /// A summary is a text result, which the toggle replaces by the message.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Summarize_TextResult_ShowsTextInPlaceOfTheBody()
    {
        _dispatcher.OnStream<SummarizeMessageQuery, AiOutput>((_, token) =>
            Parts([new AiOutput(AiOutputKind.Text, "short")], token));
        var viewModel = Create();
        viewModel.Show(_message);

        viewModel.SummarizeCommand.Execute(null);
        await viewModel.Running;

        viewModel.ShowsTextResult.Should().BeTrue();
        viewModel.ToggleOriginalCommand.Execute(null);
        viewModel.ShowsTextResult.Should().BeFalse();
    }

    /// <summary>
    /// The panel opens in Traditional Chinese when the interface is, and the radio property follows.
    /// </summary>
    [Fact]
    public void Show_TraditionalChineseInterface_DefaultsToTraditionalChinese()
    {
        var localizer = TestLocalizer.Chinese();
        localizer.SetPreference("zh-Hant");
        var viewModel = Create(localizer);
        viewModel.Show(_message);

        viewModel.SummarizeCommand.Execute(null);

        viewModel.Language.Should().Be(AiLanguage.TraditionalChinese);
        viewModel.IsTraditionalChinese.Should().BeTrue();
        viewModel.IsChinese.Should().BeFalse();
    }

    /// <summary>
    /// A refusal removes the partial answer.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SummarizeCommand_Refused_DiscardsTheText()
    {
        Answer(new AiOutput(AiOutputKind.Text, "part"), new AiOutput(AiOutputKind.Refused));
        var viewModel = Create();
        viewModel.Show(_message);

        viewModel.SummarizeCommand.Execute(null);
        await viewModel.Running;

        viewModel.Text.Should().BeEmpty();
        viewModel.ErrorText.Should().Be("The model declined to process this message.");
    }

    /// <summary>
    /// A failed request shows why, and the text follows the language.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SummarizeCommand_Failure_ShowsTheReason()
    {
        _dispatcher.OnStream<SummarizeMessageQuery, AiOutput>((_, _) => throw new AiException(AiFailure.Network));
        var localizer = TestLocalizer.English();
        var viewModel = Create(localizer);
        viewModel.Show(_message);

        viewModel.SummarizeCommand.Execute(null);
        await viewModel.Running;

        viewModel.ErrorText.Should().Be("The service could not be reached.");
        localizer.SetPreference("zh-Hans");
        viewModel.ErrorText.Should().Be("无法连接到该服务。");
    }

    /// <summary>
    /// An answer without text is reported.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SummarizeCommand_NoText_SaysSo()
    {
        Answer();
        var viewModel = Create();
        viewModel.Show(_message);

        viewModel.SummarizeCommand.Execute(null);
        await viewModel.Running;

        viewModel.ErrorText.Should().Be("The model returned no text.");
    }

    /// <summary>
    /// Stopping keeps what arrived and cancels the request.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task StopCommand_Running_KeepsThePartAndCancels()
    {
        var (viewModel, source, token) = await StartPendingAsync();

        viewModel.StopCommand.Execute(null);
        await viewModel.Running;

        token().IsCancellationRequested.Should().BeTrue();
        viewModel.Text.Should().Be("part");
        viewModel.IsOpen.Should().BeTrue();
        viewModel.IsRunning.Should().BeFalse();
        viewModel.NoticeText.Should().Be("Stopped; the answer is incomplete.");
        source.Writer.TryComplete();
    }

    /// <summary>
    /// A request that ends because its message was deleted closes the panel without an error and leaves the status line.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Summarize_MessageRemoved_ClosesThePanelAndClearsTheStatus()
    {
        var source = Channel.CreateUnbounded<AiOutput>();
        _dispatcher.OnStream<SummarizeMessageQuery, AiOutput>((_, token) => source.Reader.ReadAllAsync(token));
        var tracker = new AiActivityTracker(TestLocalizer.English());
        var viewModel = new AiAssistViewModel(
            _dispatcher, _dialogs, TestLocalizer.English(), _settings, new FakeUiThread(), tracker: tracker);
        viewModel.Show(_message);
        viewModel.SummarizeCommand.Execute(null);
        tracker.Text.Should().Be("AI is summarizing the message…");

        source.Writer.TryComplete(new MessageRemovedException());
        await viewModel.Running;

        viewModel.IsOpen.Should().BeFalse();
        viewModel.ErrorText.Should().BeNull();
        tracker.Text.Should().BeEmpty();
    }

    /// <summary>
    /// A stopped request leaves the status line.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Stop_RunningRequest_ClearsTheStatus()
    {
        var source = Channel.CreateUnbounded<AiOutput>();
        _dispatcher.OnStream<SummarizeMessageQuery, AiOutput>((_, token) => source.Reader.ReadAllAsync(token));
        var tracker = new AiActivityTracker(TestLocalizer.English());
        var viewModel = new AiAssistViewModel(
            _dispatcher, _dialogs, TestLocalizer.English(), _settings, new FakeUiThread(), tracker: tracker);
        viewModel.Show(_message);
        viewModel.SummarizeCommand.Execute(null);

        viewModel.StopCommand.Execute(null);
        await viewModel.Running;

        tracker.Text.Should().BeEmpty();
        source.Writer.TryComplete();
    }

    /// <summary>
    /// Showing another message closes the panel but leaves the request running; showing the same one again changes nothing.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Show_OtherMessage_ClosesThePanelButKeepsTheRequestRunning()
    {
        var (viewModel, source, token) = await StartPendingAsync();

        viewModel.Show(_message);
        viewModel.IsOpen.Should().BeTrue();

        viewModel.Show(_other);

        token().IsCancellationRequested.Should().BeFalse("the request goes on in the background");
        viewModel.IsOpen.Should().BeFalse();
        viewModel.Text.Should().BeEmpty();
        viewModel.IsRunning.Should().BeFalse("the panel shows the other message");
        viewModel.ErrorText.Should().BeNull();
        source.Writer.TryComplete();
    }

    /// <summary>
    /// Coming back to a message whose request still runs reopens the panel and goes on showing what arrives.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Show_BackToRunningMessage_ReopensThePanelAndFollowsTheRequest()
    {
        var (viewModel, source, _) = await StartPendingAsync();
        viewModel.Show(_other);
        await source.Writer.WriteAsync(new AiOutput(AiOutputKind.Text, " more"), TestContext.Current.CancellationToken);

        viewModel.Show(_message);

        viewModel.IsOpen.Should().BeTrue();
        viewModel.ResultMessageId.Should().Be(_message.Id);
        viewModel.Title.Should().Be("Summary");
        viewModel.IsRunning.Should().BeTrue();
        await WaitForTextAsync(viewModel, "part more");
        source.Writer.TryComplete();
        await viewModel.Running;

        viewModel.IsRunning.Should().BeFalse();
        viewModel.Text.Should().Be("part more");
        _dispatcher.Sent<SummarizeMessageQuery>().Should().ContainSingle("coming back asks nothing again");
    }

    /// <summary>
    /// A request that finished while another message was shown is there when the user comes back, a summary included.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Show_BackToFinishedMessage_ShowsTheResult()
    {
        var (viewModel, source, _) = await StartPendingAsync();
        var finished = viewModel.Running;
        viewModel.Show(_other);
        source.Writer.TryComplete();
        await finished;

        viewModel.Show(_message);

        viewModel.IsOpen.Should().BeTrue();
        viewModel.IsRunning.Should().BeFalse();
        viewModel.ShowsTextResult.Should().BeTrue();
        viewModel.Text.Should().Be("part");
        _dispatcher.Sent<SummarizeMessageQuery>().Should().ContainSingle();
    }

    /// <summary>
    /// Closing the panel stops its request for good; coming back later shows nothing.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Close_RunningRequest_CancelsItAndForgetsIt()
    {
        var (viewModel, source, token) = await StartPendingAsync();

        viewModel.CloseCommand.Execute(null);
        viewModel.Show(_other);
        viewModel.Show(_message);

        token().IsCancellationRequested.Should().BeTrue();
        viewModel.IsOpen.Should().BeFalse();
        source.Writer.TryComplete();
    }

    /// <summary>
    /// A message that is deleted while its request runs in the background leaves nothing to come back to.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Show_BackToMessageRemovedInTheMeantime_ShowsNothing()
    {
        var (viewModel, source, _) = await StartPendingAsync();
        var running = viewModel.Running;
        viewModel.Show(_other);

        source.Writer.TryComplete(new MessageRemovedException());
        await running;
        viewModel.Show(_message);

        viewModel.IsOpen.Should().BeFalse();
        viewModel.ErrorText.Should().BeNull();
    }

    /// <summary>
    /// When one panel closes a request that another panel shows too, the other panel closes as well.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Close_SharedRequest_ClosesTheOtherPanelToo()
    {
        var (main, source, _) = await StartPendingAsync();
        var window = main.CreateForWindow();
        window.Show(_message);
        window.IsOpen.Should().BeTrue();

        var running = main.Running;
        main.CloseCommand.Execute(null);
        await running;

        window.IsOpen.Should().BeFalse();
        window.IsRunning.Should().BeFalse();
        source.Writer.TryComplete();
        window.Dispose();
    }

    /// <summary>
    /// A stop in one panel leaves the answer in the other, marked as stopped.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Stop_SharedRequest_MarksTheAnswerInBothPanels()
    {
        var (main, source, _) = await StartPendingAsync();
        var window = main.CreateForWindow();
        window.Show(_message);

        main.StopCommand.Execute(null);
        await main.Running;

        window.IsOpen.Should().BeTrue();
        window.Text.Should().Be("part");
        window.NoticeText.Should().Be("Stopped; the answer is incomplete.");
        source.Writer.TryComplete();
        window.Dispose();
    }

    /// <summary>
    /// A request that is deleted while its panel is shown closes the panel.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Summarize_MessageRemovedWhileShown_ClosesThePanel()
    {
        var (viewModel, source, _) = await StartPendingAsync();

        source.Writer.TryComplete(new MessageRemovedException());
        await viewModel.Running;

        viewModel.IsOpen.Should().BeFalse();
        viewModel.IsRunning.Should().BeFalse();
    }

    /// <summary>
    /// A request in the background stops when its feature loses its service.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task AiChanged_FeatureUnassignedWhileInTheBackground_CancelsTheRequest()
    {
        var (viewModel, source, token) = await StartPendingAsync();
        viewModel.Show(_other);

        _settings.SetAi(_settings.Ai with { Assignments = _settings.Ai.Assignments with { Summary = null } });

        token().IsCancellationRequested.Should().BeTrue();
        source.Writer.TryComplete();
    }

    /// <summary>
    /// Closing a message window leaves its request running, and the main window finds it again.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Dispose_WindowViewModel_KeepsTheRequestRunning()
    {
        var source = Channel.CreateUnbounded<AiOutput>();
        var seen = CancellationToken.None;
        _dispatcher.OnStream<SummarizeMessageQuery, AiOutput>((_, token) =>
        {
            seen = token;
            return source.Reader.ReadAllAsync(token);
        });
        var main = Create();
        var window = main.CreateForWindow();
        window.Show(_message);
        window.SummarizeCommand.Execute(null);

        window.Dispose();
        main.Show(_message);

        seen.IsCancellationRequested.Should().BeFalse();
        main.IsOpen.Should().BeTrue();
        main.IsRunning.Should().BeTrue();
        source.Writer.TryComplete();
        await main.Running;
    }

    /// <summary>
    /// Only two requests run at a time; a third waits in line, says so, and starts when one has finished.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Summarize_ThirdConcurrentRequest_WaitsForAFreeSlot()
    {
        var sources = new Dictionary<Guid, Channel<AiOutput>>();
        _dispatcher.OnStream<SummarizeMessageQuery, AiOutput>((query, token) =>
        {
            var source = Channel.CreateUnbounded<AiOutput>();
            sources[query.MessageId] = source;
            return source.Reader.ReadAllAsync(token);
        });
        var viewModel = Create();
        foreach (var message in new[] { _message, _other, _third })
        {
            viewModel.Show(message);
            viewModel.SummarizeCommand.Execute(null);
        }

        viewModel.IsRunning.Should().BeTrue();
        viewModel.IsQueued.Should().BeTrue();
        _dispatcher.Sent<SummarizeMessageQuery>().Should().HaveCount(2);

        var first = sources[_message.Id];
        first.Writer.TryComplete();
        while (_dispatcher.Sent<SummarizeMessageQuery>().Count < 3)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(5), TestContext.Current.CancellationToken);
        }

        viewModel.IsQueued.Should().BeFalse();
        sources[_other.Id].Writer.TryComplete();
        sources[_third.Id].Writer.TryComplete();
        await viewModel.Running;
    }

    /// <summary>
    /// The answer can be copied.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task CopyCommand_Answer_CopiesIt()
    {
        Answer(new AiOutput(AiOutputKind.Text, "copy me"));
        var viewModel = Create();
        viewModel.Show(_message);
        viewModel.CopyCommand.CanExecute(null).Should().BeFalse();
        viewModel.SummarizeCommand.Execute(null);
        await viewModel.Running;

        await viewModel.CopyCommand.ExecuteAsync(null);

        _dialogs.CopiedTexts.Should().Equal("copy me");
    }

    /// <summary>
    /// A message with a kept translation shows it by itself, without asking for a translation; closing it lasts only
    /// until the message is shown again.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Show_KeptHtmlTranslation_OpensItWithoutAsking()
    {
        _dispatcher.On<GetKeptTranslationQuery>(q => q.MessageId == _message.Id
            ? new AiResult("你好", true, false, "<p>你好</p>", 2)
            : null);
        var viewModel = Create();

        viewModel.Show(_message);
        await viewModel.Lookup;

        viewModel.IsOpen.Should().BeTrue();
        viewModel.Title.Should().Be("Translation");
        viewModel.ResultMessageId.Should().Be(_message.Id);
        viewModel.ShowsHtmlResult.Should().BeTrue();
        viewModel.ShowsTextResult.Should().BeFalse();
        viewModel.Text.Should().Be("你好");
        viewModel.IsRunning.Should().BeFalse();
        viewModel.NoticeText.Should().Contain("only its beginning").And.Contain("2");
        viewModel.ToggleOriginalCommand.CanExecute(null).Should().BeTrue();
        _dispatcher.Sent<TranslateMessageQuery>().Should().BeEmpty();

        viewModel.CloseCommand.Execute(null);
        viewModel.Show(_other);
        await viewModel.Lookup;
        viewModel.IsOpen.Should().BeFalse("the other message has no translation");
        viewModel.Show(_message);
        await viewModel.Lookup;
        viewModel.ShowsHtmlResult.Should().BeTrue();
    }

    /// <summary>
    /// The lookup uses the language of the interface, and a plain translation is shown as text.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Show_KeptTextTranslation_UsesTheInterfaceLanguage()
    {
        _dispatcher.On<GetKeptTranslationQuery>(_ => new AiResult("你好", false, true));
        var localizer = TestLocalizer.Chinese();
        localizer.SetPreference("zh-Hant");
        var viewModel = Create(localizer);

        viewModel.Show(_message);
        await viewModel.Lookup;

        _dispatcher.Sent<GetKeptTranslationQuery>().Should().ContainSingle().Which.Should().Be(
            new GetKeptTranslationQuery(_message.AccountId, _message.Id, AiLanguage.TraditionalChinese));
        viewModel.Language.Should().Be(AiLanguage.TraditionalChinese);
        viewModel.ShowsTextResult.Should().BeTrue();
        viewModel.NoticeText.Should().NotBeNull();
    }

    /// <summary>
    /// Without a service for translating, nothing is looked up and no panel opens.
    /// </summary>
    [Fact]
    public void Show_NoTranslationService_LooksNothingUp()
    {
        _settings.SetAi(_settings.Ai with { Assignments = _settings.Ai.Assignments with { Translation = null } });
        var viewModel = Create();

        viewModel.Show(_message);

        _dispatcher.Sent<GetKeptTranslationQuery>().Should().BeEmpty();
        viewModel.IsOpen.Should().BeFalse();
    }

    /// <summary>
    /// A service chosen while a message is shown brings up its kept translation.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task AiChanged_TranslationAssigned_ShowsTheKeptTranslation()
    {
        var ready = _settings.Ai;
        _settings.SetAi(ready with { Assignments = ready.Assignments with { Translation = null } });
        _dispatcher.On<GetKeptTranslationQuery>(_ => new AiResult("kept", false, false));
        var viewModel = Create();
        viewModel.Show(_message);

        _settings.SetAi(ready);
        await viewModel.Lookup;

        viewModel.Text.Should().Be("kept");
        viewModel.IsOpen.Should().BeTrue();
    }

    /// <summary>
    /// A translation that is found only after the user moved on or started something else is ignored.
    /// </summary>
    /// <param name="summarize">Whether the user asks for a summary instead of showing another message.</param>
    /// <returns>A task that completes when the test finished.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Show_LateTranslation_IsIgnored(bool summarize)
    {
        var late = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dispatcher.OnAsync<GetKeptTranslationQuery>((q, _) =>
            q.MessageId == _message.Id ? late.Task : Task.FromResult<object?>(null));
        Answer(new AiOutput(AiOutputKind.Text, "summary"));
        var viewModel = Create();
        viewModel.Show(_message);
        var first = viewModel.Lookup;

        if (summarize)
        {
            viewModel.SummarizeCommand.Execute(null);
            await viewModel.Running;
        }
        else
        {
            viewModel.Show(_other);
        }

        late.SetResult(new AiResult("late", false, false));
        await first;

        viewModel.Text.Should().Be(summarize ? "summary" : string.Empty);
        viewModel.IsOpen.Should().Be(summarize);
    }

    /// <summary>
    /// A failed lookup leaves the message as it is, without an error.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Show_LookupFails_StaysClosed()
    {
        _dispatcher.On<GetKeptTranslationQuery>(_ => throw new InvalidOperationException("broken"));
        var viewModel = Create();

        viewModel.Show(_message);
        await viewModel.Lookup;

        viewModel.IsOpen.Should().BeFalse();
        viewModel.ErrorText.Should().BeNull();
    }

    /// <summary>
    /// Builds settings that allow requests.
    /// </summary>
    /// <returns>The settings.</returns>
    internal static AiConfiguration Ready()
    {
        var id = Guid.NewGuid();
        var profile = new AiProfile(
            id,
            "Test",
            AiProvider.Claude,
            "https://api.anthropic.com",
            AiModels.DefaultClaudeModel,
            AiConfiguration.DefaultMaxInputCharacters,
            "Claude|https://api.anthropic.com");
        return new AiConfiguration([profile], new AiAssignments(id, id, id, id));
    }

    /// <summary>
    /// Streams prepared parts.
    /// </summary>
    /// <param name="parts">The parts.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The stream.</returns>
    internal static async IAsyncEnumerable<AiOutput> Parts(
        AiOutput[] parts,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var part in parts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.CompletedTask;
            yield return part;
        }
    }

    /// <summary>
    /// Makes summaries answer with the given parts.
    /// </summary>
    /// <param name="parts">The parts.</param>
    private void Answer(params AiOutput[] parts)
    {
        _dispatcher.OnStream<SummarizeMessageQuery, AiOutput>((_, token) => Parts(parts, token));
    }

    /// <summary>
    /// Starts a summary that has delivered one part and waits for more.
    /// </summary>
    /// <returns>The view model, the source of further parts and the token of the request.</returns>
    private async Task<(AiAssistViewModel ViewModel, Channel<AiOutput> Source, Func<CancellationToken> Token)> StartPendingAsync()
    {
        var source = Channel.CreateUnbounded<AiOutput>();
        var seen = CancellationToken.None;
        _dispatcher.OnStream<SummarizeMessageQuery, AiOutput>((_, token) =>
        {
            seen = token;
            return source.Reader.ReadAllAsync(token);
        });
        var viewModel = Create();
        viewModel.Show(_message);
        viewModel.SummarizeCommand.Execute(null);
        viewModel.IsWaiting.Should().BeTrue();

        await source.Writer.WriteAsync(new AiOutput(AiOutputKind.Text, "part"), TestContext.Current.CancellationToken);
        while (viewModel.Text.Length == 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(5), TestContext.Current.CancellationToken);
        }

        return (viewModel, source, () => seen);
    }

    /// <summary>
    /// Waits until the panel shows a text.
    /// </summary>
    /// <param name="viewModel">The view model.</param>
    /// <param name="text">The text.</param>
    /// <returns>A task that completes when the text is shown.</returns>
    private static async Task WaitForTextAsync(AiAssistViewModel viewModel, string text)
    {
        while (viewModel.Text != text)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(5), TestContext.Current.CancellationToken);
        }
    }

    /// <summary>
    /// Creates the view model.
    /// </summary>
    /// <param name="localizer">The localizer; English by default.</param>
    /// <returns>The view model.</returns>
    private AiAssistViewModel Create(Swiftlet.Desktop.Localization.ILocalizer? localizer = null)
    {
        return new AiAssistViewModel(
            _dispatcher, _dialogs, localizer ?? TestLocalizer.English(), _settings, new FakeUiThread());
    }
}
