using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Mediator;
using Swiftlet.Application.Ai;
using Swiftlet.Application.Labels;
using Swiftlet.Application.Messages;
using Swiftlet.Desktop.ViewModels.Ai;
using Swiftlet.Domain.Folders;
using Swiftlet.Domain.Labels;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests the classification dialog and the message menu of the main window.
/// </summary>
public sealed class ClassifyViewModelTests
{
    /// <summary>
    /// The dispatcher.
    /// </summary>
    private readonly FakeDispatcher _dispatcher = new();

    /// <summary>
    /// A label.
    /// </summary>
    private readonly Label _work = Label.Create("Work", "#E53935");

    /// <summary>
    /// A second label.
    /// </summary>
    private readonly Label _home = Label.Create("Home", "#1E88E5");

    /// <summary>
    /// The selected messages.
    /// </summary>
    private readonly List<MailMessage> _messages;

    /// <summary>
    /// Initializes a new instance of the <see cref="ClassifyViewModelTests"/> class.
    /// </summary>
    public ClassifyViewModelTests()
    {
        var account = TestData.Account();
        var inbox = TestData.Folder(account, "INBOX", FolderRole.Inbox);
        _messages = [TestData.Message(account, inbox, 1, "one"), TestData.Message(account, inbox, 2, "two")];
        _dispatcher.On<SetMessageLabelCommand>(_ => Unit.Value);
    }

    /// <summary>
    /// Suggestions arrive ticked, the others say there is nothing, and nothing is saved before applying.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Start_Results_ShowsSuggestions()
    {
        AnswerFirstOnly();
        var viewModel = Create();

        viewModel.Start();
        await viewModel.Running;

        viewModel.ProgressText.Should().Be("2 of 2 done");
        viewModel.Items[0].Suggestions.Select(s => (s.Text, s.IsChecked)).Should().Equal(
            ("Label: Work", true), ("Label: Home", true));
        viewModel.Items[0].StatusText.Should().BeNull();
        viewModel.Items[1].StatusText.Should().Be("No suggestion");
        viewModel.ApplyCommand.CanExecute(null).Should().BeTrue();
        _dispatcher.Sent<SetMessageLabelCommand>().Should().BeEmpty();
    }

    /// <summary>
    /// Applying saves only what is ticked and closes.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ApplyCommand_Unticked_SavesOnlyTicked()
    {
        AnswerFirstOnly();
        var viewModel = Create();
        var closed = false;
        viewModel.CloseRequested += (_, _) => closed = true;
        viewModel.Start();
        await viewModel.Running;
        viewModel.Items[0].Suggestions[0].IsChecked = false;

        await viewModel.ApplyCommand.ExecuteAsync(null);

        _dispatcher.Sent<SetMessageLabelCommand>().Should().ContainSingle().Which.Should().Be(
            new SetMessageLabelCommand(_messages[0].AccountId, _messages[0].Id, _home.Id, true));
        viewModel.HasChanges.Should().BeTrue();
        closed.Should().BeTrue();
    }

    /// <summary>
    /// A suggested new label is shown ticked, and applying creates it once for every message that gets it.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ApplyCommand_NewLabelForTwoMessages_CreatesItOnce()
    {
        var created = Guid.NewGuid();
        _dispatcher.On<CreateLabelCommand>(_ => created);
        _dispatcher.OnStream<ClassifyMessagesQuery, MessageClassification>((query, token) => Results(
            [
                new(query.Messages[0], ClassificationStatus.Suggested, []) { NewLabelNames = ["Invoices"] },
                new(query.Messages[1], ClassificationStatus.Suggested, []) { NewLabelNames = ["invoices"] },
            ],
            token));
        var viewModel = Create();
        viewModel.Start();
        await viewModel.Running;
        viewModel.Items[0].Suggestions.Select(s => (s.Text, s.IsChecked)).Should().Equal(("New label: Invoices", true));

        await viewModel.ApplyCommand.ExecuteAsync(null);

        _dispatcher.Sent<CreateLabelCommand>().Should().ContainSingle().Which.Name.Should().Be("Invoices");
        _dispatcher.Sent<SetMessageLabelCommand>().Select(c => (c.MessageId, c.LabelId)).Should().Equal(
            (_messages[0].Id, created), (_messages[1].Id, created));
        viewModel.HasChanges.Should().BeTrue();
    }

    /// <summary>
    /// The request carries the language of the interface, so new label names follow it.
    /// </summary>
    /// <param name="chinese">Whether the interface is Chinese.</param>
    /// <returns>A task that completes when the test finished.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Start_InterfaceLanguage_IsSentWithTheRequest(bool chinese)
    {
        var language = (AiLanguage?)null;
        _dispatcher.OnStream<ClassifyMessagesQuery, MessageClassification>((query, token) =>
        {
            language = query.Language;
            return Results([], token);
        });
        var localizer = chinese ? TestLocalizer.Chinese() : TestLocalizer.English();
        var viewModel = new ClassifyViewModel(_dispatcher, localizer, _messages, [_work]);

        viewModel.Start();
        await viewModel.Running;

        language.Should().Be(chinese ? AiLanguage.SimplifiedChinese : AiLanguage.English);
    }

    /// <summary>
    /// A message deleted while the request runs is marked as such, has no suggestions and the status line is cleared at the end.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Start_MessageRemoved_ShowsItAndEndsTheStatus()
    {
        _dispatcher.OnStream<ClassifyMessagesQuery, MessageClassification>((query, token) => Results(
            [
                new(query.Messages[0], ClassificationStatus.Removed, []),
                new(query.Messages[1], ClassificationStatus.NoSuggestion, []),
            ],
            token));
        var tracker = new Swiftlet.Desktop.Services.AiActivityTracker(TestLocalizer.English());
        var viewModel = new ClassifyViewModel(_dispatcher, TestLocalizer.English(), _messages, [_work, _home], tracker: tracker);

        viewModel.Start();
        await viewModel.Running;

        viewModel.Items[0].StatusText.Should().Be("Deleted; not classified.");
        viewModel.Items[0].Suggestions.Should().BeEmpty();
        tracker.Text.Should().BeEmpty();
    }

    /// <summary>
    /// A new label nobody ticked is not created.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ApplyCommand_NewLabelUnticked_CreatesNothing()
    {
        _dispatcher.On<CreateLabelCommand>(_ => Guid.NewGuid());
        _dispatcher.OnStream<ClassifyMessagesQuery, MessageClassification>((query, token) => Results(
            [
                new(query.Messages[0], ClassificationStatus.Suggested, []) { NewLabelNames = ["Invoices"] },
                new(query.Messages[1], ClassificationStatus.NoSuggestion, []),
            ],
            token));
        var viewModel = Create();
        viewModel.Start();
        await viewModel.Running;
        viewModel.Items[0].Suggestions[0].IsChecked = false;

        await viewModel.ApplyCommand.ExecuteAsync(null);

        _dispatcher.Sent<CreateLabelCommand>().Should().BeEmpty();
        _dispatcher.Sent<SetMessageLabelCommand>().Should().BeEmpty();
        viewModel.HasChanges.Should().BeFalse();
    }

    /// <summary>
    /// A failed save keeps the window open, and what was saved before counts as a change.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ApplyCommand_SecondSaveFails_ShowsItAndKeepsOpen()
    {
        AnswerFirstOnly();
        var saves = 0;
        _dispatcher.On<SetMessageLabelCommand>(_ => ++saves == 2 ? throw new InvalidOperationException("disk full") : Unit.Value);
        var viewModel = Create();
        var closed = false;
        viewModel.CloseRequested += (_, _) => closed = true;
        viewModel.Start();
        await viewModel.Running;

        await viewModel.ApplyCommand.ExecuteAsync(null);

        viewModel.ErrorText.Should().Be("Could not apply the suggestions: disk full");
        viewModel.HasChanges.Should().BeTrue();
        closed.Should().BeFalse();
    }

    /// <summary>
    /// A failure of the whole request is shown and the unanswered messages say so.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Start_RequestFails_ShowsTheReason()
    {
        _dispatcher.OnStream<ClassifyMessagesQuery, MessageClassification>((_, _) => throw new AiException(AiFailure.Network));
        var viewModel = Create();

        viewModel.Start();
        await viewModel.Running;

        viewModel.ErrorText.Should().Be("The service could not be reached.");
        viewModel.Items.Should().OnlyContain(i => i.StatusText == "Not classified");
        viewModel.ApplyCommand.CanExecute(null).Should().BeFalse();
    }

    /// <summary>
    /// A message whose request failed shows the reason the service gave.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Start_OneMessageRefused_ShowsTheReasonOfTheService()
    {
        _dispatcher.OnStream<ClassifyMessagesQuery, MessageClassification>((query, _) => new[]
        {
            new MessageClassification(query.Messages[0], ClassificationStatus.Failed, [], AiFailure.Rejected)
            {
                FailureStatus = 400,
                FailureDetail = "context too small",
            },
        }.ToAsyncEnumerable());
        var viewModel = Create();

        viewModel.Start();
        await viewModel.Running;

        viewModel.Items[0].StatusText.Should().EndWith("\nHTTP 400: context too small");
    }

    /// <summary>
    /// A reason shared by several messages is shown on the first of them only.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Start_SameReasonTwice_ShowsItOnce()
    {
        _dispatcher.OnStream<ClassifyMessagesQuery, MessageClassification>((query, _) => query.Messages
            .Take(2)
            .Select(m => new MessageClassification(m, ClassificationStatus.Failed, [], AiFailure.Rejected)
            {
                FailureStatus = 400,
                FailureDetail = "context too small",
            })
            .ToAsyncEnumerable());
        var viewModel = Create();

        viewModel.Start();
        await viewModel.Running;

        viewModel.Items[0].StatusText.Should().EndWith("\nHTTP 400: context too small");
        viewModel.Items[1].StatusText.Should().Be("The service rejected the request.");
    }

    /// <summary>
    /// Only the first twenty messages are listed, with a note.
    /// </summary>
    [Fact]
    public void Constructor_ManyMessages_LimitsAndSaysSo()
    {
        var many = Enumerable.Repeat(_messages[0], 21).ToList();

        var viewModel = new ClassifyViewModel(_dispatcher, TestLocalizer.English(), many, [_work]);

        viewModel.Items.Should().HaveCount(ClassifyMessagesQuery.MaxMessages);
        viewModel.LimitText.Should().Contain("20");
    }

    /// <summary>
    /// The menu command passes the selection and the labels to the dialog and reloads after changes.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ClassifySelectedCommand_Changes_ReloadsTheList()
    {
        var scenario = new MainWindowViewModelTests.Scenario(withAi: true);
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];
        scenario.ViewModel.SelectedMessage = item;
        await scenario.ViewModel.WhenIdleAsync();
        scenario.Dialogs.OnClassify = () =>
        {
            scenario.Messages.Single(m => m.Id == item.Id).AddLabel(Label.Create("Work", "#E53935"));
            return true;
        };

        await scenario.ViewModel.ClassifySelectedCommand.ExecuteAsync(null);

        var call = scenario.Dialogs.ClassifyCalls.Should().ContainSingle().Subject;
        call.Messages.Should().ContainSingle().Which.Id.Should().Be(item.Id);
        call.Labels.Should().ContainSingle().Which.Name.Should().Be("Work");
        scenario.ViewModel.Messages.Single(m => m.Id == item.Id).HasLabels.Should().BeTrue();
    }

    /// <summary>
    /// Without AI there is no classification.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ClassifySelectedCommand_WithoutAi_CannotExecute()
    {
        var scenario = new MainWindowViewModelTests.Scenario();
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.RefreshAiMenu();

        scenario.ViewModel.ClassifySelectedCommand.CanExecute(null).Should().BeFalse();
    }

    /// <summary>
    /// A freshly loaded copy of a message updates the labels of its list item.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Update_FreshCopy_TakesTheLabels()
    {
        var scenario = new MainWindowViewModelTests.Scenario();
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];
        var fresh = item.Message.CopyToFolder(item.Message.FolderId, item.Message.Uid, true);
        fresh.AddLabel(_work);

        item.Update(fresh);

        item.Labels.Should().ContainSingle().Which.Name.Should().Be("Work");
    }

    /// <summary>
    /// Streams suggestions for the first message and none for the second.
    /// </summary>
    private void AnswerFirstOnly()
    {
        _dispatcher.OnStream<ClassifyMessagesQuery, MessageClassification>((query, token) => Results(
            [
                new(query.Messages[0], ClassificationStatus.Suggested, [_work.Id, _home.Id]),
                new(query.Messages[1], ClassificationStatus.NoSuggestion, []),
            ],
            token));
    }

    /// <summary>
    /// Streams prepared results.
    /// </summary>
    /// <param name="results">The results.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The stream.</returns>
    internal static async IAsyncEnumerable<MessageClassification> Results(
        MessageClassification[] results,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var result in results)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.CompletedTask;
            yield return result;
        }
    }

    /// <summary>
    /// Creates the dialog view model in English.
    /// </summary>
    /// <returns>The view model.</returns>
    private ClassifyViewModel Create()
    {
        return new ClassifyViewModel(_dispatcher, TestLocalizer.English(), _messages, [_work, _home]);
    }
}
