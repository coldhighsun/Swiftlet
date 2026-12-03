using AwesomeAssertions;
using Mediator;
using Swiftlet.Application.Abstractions;
using Swiftlet.Application.Sending;
using Swiftlet.Desktop.Services;
using Swiftlet.Desktop.ViewModels.Compose;
using Swiftlet.Desktop.ViewModels.Main;
using Swiftlet.Domain.Drafts;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests for drafts kept locally: the tree node, its page, and continuing to write one.
/// </summary>
public class LocalDraftsTests
{
    /// <summary>
    /// Sets up a scenario whose store holds the given drafts.
    /// </summary>
    /// <param name="drafts">The drafts in the store; the test may change the list before starting.</param>
    /// <returns>The scenario.</returns>
    private static MainWindowViewModelTests.Scenario CreateScenario(List<LocalDraftSummary> drafts)
    {
        var scenario = new MainWindowViewModelTests.Scenario();
        scenario.Dispatcher.On<GetLocalDraftCountsQuery>(_ => (IReadOnlyDictionary<Guid, int>)drafts
            .GroupBy(d => d.AccountId)
            .ToDictionary(g => g.Key, g => g.Count()));
        scenario.Dispatcher.On<GetLocalDraftsQuery>(q => (IReadOnlyList<LocalDraftSummary>)drafts.Where(d => d.AccountId == q.AccountId).ToList());
        scenario.Dispatcher.On<DiscardDraftCommand>(c =>
        {
            drafts.RemoveAll(d => d.Id == c.Draft.LocalId);
            return Unit.Value;
        });
        return scenario;
    }

    /// <summary>
    /// Verifies the node is in the tree below the accounts, above the labels, with the number of drafts.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task Start_WithLocalDrafts_ShowsTheNodeBelowTheAccountsWithTheCount()
    {
        var drafts = new List<LocalDraftSummary>();
        var scenario = CreateScenario(drafts);
        drafts.Add(new(Guid.NewGuid(), scenario.Account.Id, "Plans", "bob@example.com", DateTimeOffset.UtcNow));
        drafts.Add(new(Guid.NewGuid(), scenario.Account.Id, "More", string.Empty, DateTimeOffset.UtcNow));

        await scenario.StartAsync();

        var roots = scenario.ViewModel.TreeRoots;
        var node = scenario.ViewModel.LocalDraftsNode;
        roots.Should().Contain(node);
        roots.IndexOf(node).Should().BeGreaterThan(roots.IndexOf(roots.OfType<AccountNodeViewModel>().Single()));
        roots.IndexOf(node).Should().BeLessThan(roots.IndexOf(roots.OfType<LabelSectionNodeViewModel>().Single()));
        node.Count.Should().Be(2);
    }

    /// <summary>
    /// Verifies there is no node without local drafts.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task Start_WithoutLocalDrafts_HasNoNode()
    {
        var scenario = CreateScenario([]);

        await scenario.StartAsync();

        scenario.ViewModel.TreeRoots.Should().NotContain(scenario.ViewModel.LocalDraftsNode);
    }

    /// <summary>
    /// Verifies selecting the node lists the drafts, and deleting the last one removes the node and the page.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task DeleteCommand_LastDraft_RemovesTheNodeAndLeavesThePage()
    {
        var drafts = new List<LocalDraftSummary>();
        var scenario = CreateScenario(drafts);
        var id = Guid.NewGuid();
        drafts.Add(new(id, scenario.Account.Id, "Plans", "bob@example.com", DateTimeOffset.UtcNow));
        scenario.Dialogs.ConfirmResult = true;
        await scenario.StartAsync();

        scenario.ViewModel.SelectedNode = scenario.ViewModel.LocalDraftsNode;
        await scenario.ViewModel.WhenIdleAsync();
        var page = scenario.ViewModel.LocalDraftsPage;

        page.Should().NotBeNull();
        page!.Rows.Should().ContainSingle().Which.Subject.Should().Be("Plans");
        await page.DeleteCommand.ExecuteAsync(page.Rows[0]);

        scenario.Dispatcher.Sent<DiscardDraftCommand>().Should().ContainSingle().Which.Draft.LocalId.Should().Be(id);
        scenario.ViewModel.TreeRoots.Should().NotContain(scenario.ViewModel.LocalDraftsNode);
        scenario.ViewModel.LocalDraftsPage.Should().BeNull();
        scenario.ViewModel.SelectedNode.Should().Be(scenario.ViewModel.UnifiedInbox);
    }

    /// <summary>
    /// Verifies a row carries the preview, placeholders for a missing subject and recipients, and the account's look.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task Load_Drafts_FillsTheRowFields()
    {
        var drafts = new List<LocalDraftSummary>();
        var scenario = CreateScenario(drafts);
        var now = DateTimeOffset.UtcNow;
        drafts.Add(new(Guid.NewGuid(), scenario.Account.Id, "Plans", "bob@example.com", now, "Hello there", true));
        drafts.Add(new(Guid.NewGuid(), scenario.Account.Id, string.Empty, string.Empty, now.AddMinutes(-5)));
        await scenario.StartAsync();

        scenario.ViewModel.SelectedNode = scenario.ViewModel.LocalDraftsNode;
        await scenario.ViewModel.WhenIdleAsync();

        var rows = scenario.ViewModel.LocalDraftsPage!.Rows;
        rows.Should().HaveCount(2);
        rows[0].Subject.Should().Be("Plans");
        rows[0].HasSubject.Should().BeTrue();
        rows[0].Preview.Should().Be("Hello there");
        rows[0].HasPreview.Should().BeTrue();
        rows[0].HasAttachments.Should().BeTrue();
        rows[0].Initial.Should().Be(scenario.ViewModel.Accounts.Single().Initial);
        rows[0].ShowAccountName.Should().BeFalse("there is only one account");
        rows[1].HasSubject.Should().BeFalse();
        rows[1].HasRecipients.Should().BeFalse();
        rows[1].HasPreview.Should().BeFalse();
        scenario.ViewModel.LocalDraftsPage.CountText.Should().Be("2");
    }

    /// <summary>
    /// Verifies the time is worded like the message list: the time today, the day this year, else the date.
    /// </summary>
    [Fact]
    public void TimeText_DifferentDays_WordsLikeTheMessageList()
    {
        var now = new DateTimeOffset(2026, 6, 15, 12, 0, 0, DateTimeOffset.Now.Offset);

        LocalDraftsPageViewModel.TimeText(now.AddHours(-1), now).Should().Be(now.AddHours(-1).ToString("t", System.Globalization.CultureInfo.CurrentCulture));
        LocalDraftsPageViewModel.TimeText(now.AddDays(-10), now).Should().Be(now.AddDays(-10).ToString("M", System.Globalization.CultureInfo.CurrentCulture));
        LocalDraftsPageViewModel.TimeText(now.AddYears(-1), now).Should().Be(now.AddYears(-1).ToString("d", System.Globalization.CultureInfo.CurrentCulture));
    }

    /// <summary>
    /// Verifies declining the deletion keeps the draft.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task DeleteCommand_Declined_KeepsTheDraft()
    {
        var drafts = new List<LocalDraftSummary>();
        var scenario = CreateScenario(drafts);
        drafts.Add(new(Guid.NewGuid(), scenario.Account.Id, "Plans", string.Empty, DateTimeOffset.UtcNow));
        scenario.Dialogs.ConfirmResult = false;
        await scenario.StartAsync();
        scenario.ViewModel.SelectedNode = scenario.ViewModel.LocalDraftsNode;
        await scenario.ViewModel.WhenIdleAsync();
        var page = scenario.ViewModel.LocalDraftsPage!;

        await page.DeleteCommand.ExecuteAsync(page.Rows[0]);

        scenario.Dispatcher.Sent<DiscardDraftCommand>().Should().BeEmpty();
        drafts.Should().ContainSingle();
    }

    /// <summary>
    /// Verifies opening a draft shows a compose window carrying the stored message.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task OpenCommand_Draft_OpensComposeWithTheStoredMessage()
    {
        var drafts = new List<LocalDraftSummary>();
        var scenario = CreateScenario(drafts);
        var id = Guid.NewGuid();
        drafts.Add(new(id, scenario.Account.Id, "Plans", "bob@example.com", DateTimeOffset.UtcNow));
        var message = new OutgoingMessage { To = ["bob@example.com"], Subject = "Plans" };
        scenario.Dispatcher.On<GetLocalDraftQuery>(_ => new LocalDraftContent(id, scenario.Account.Id, message));
        await scenario.StartAsync();
        scenario.ViewModel.SelectedNode = scenario.ViewModel.LocalDraftsNode;
        await scenario.ViewModel.WhenIdleAsync();
        var page = scenario.ViewModel.LocalDraftsPage!;

        await page.OpenCommand.ExecuteAsync(page.Rows[0]);

        var request = scenario.Dialogs.ComposeRequests.Should().ContainSingle().Subject;
        request.Draft.Should().NotBeNull();
        request.Draft!.Id.Should().Be(id);
        request.Draft.Message.Subject.Should().Be("Plans");
    }

    /// <summary>
    /// Verifies a compose window opened from a draft shows its content and replaces that draft when saving.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task Constructor_LocalDraft_FillsTheWindowAndReplacesTheDraftOnSave()
    {
        var account = TestData.Account();
        var id = Guid.NewGuid();
        var message = new OutgoingMessage
        {
            To = ["bob@example.com"],
            Cc = ["c@example.com"],
            Subject = "Plans",
            TextBody = "text",
            InReplyTo = "orig@example.com",
            Attachments = [new OutgoingAttachment("notes.txt", "text/plain", new byte[] { 65, 66 })],
        };
        var dispatcher = new FakeDispatcher();
        dispatcher.On<SaveDraftCommand>(_ => DraftReference.ForLocal(id));
        var viewModel = new ComposeViewModel(
            dispatcher,
            new FakeDialogService(),
            TestLocalizer.English(),
            [account],
            new ComposeRequest(ComposeMode.New, account.Id, string.Empty, string.Empty, string.Empty, null, Draft: new LocalDraftContent(id, account.Id, message)));
        var folder = Path.GetDirectoryName(viewModel.Attachments[0].Path)!;
        try
        {
            viewModel.To.Should().Be("bob@example.com");
            viewModel.Cc.Should().Be("c@example.com");
            viewModel.IsCcBccShown.Should().BeTrue();
            viewModel.Subject.Should().Be("Plans");
            viewModel.Body.Should().Be("text");
            viewModel.HasSavedDraft.Should().BeTrue();
            viewModel.HasUnsavedDraft.Should().BeFalse("nothing changed since it was stored");
            (await File.ReadAllBytesAsync(viewModel.Attachments.Single().Path, TestContext.Current.CancellationToken)).Should().Equal(65, 66);

            viewModel.Body = "text more";
            await viewModel.AutoSaveDraftAsync();

            var saved = dispatcher.Sent<SaveDraftCommand>().Should().ContainSingle().Subject;
            saved.Previous!.LocalId.Should().Be(id);
            saved.Message.InReplyTo.Should().Be("orig@example.com");
            viewModel.DraftStatus.Should().Contain("computer");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    /// <summary>
    /// Verifies a draft written as HTML opens in the HTML editor with its formatting.
    /// </summary>
    [Fact]
    public void Constructor_HtmlLocalDraft_OpensTheEditorWithTheFormatting()
    {
        var account = TestData.Account();
        var id = Guid.NewGuid();
        var message = new OutgoingMessage
        {
            To = ["bob@example.com"],
            TextBody = "hello",
            HtmlBody = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"></head><body><div style=\"white-space:pre-wrap\"><b>hello</b></div></body></html>",
        };

        var viewModel = new ComposeViewModel(
            new FakeDispatcher(),
            new FakeDialogService(),
            TestLocalizer.English(),
            [account],
            new ComposeRequest(ComposeMode.New, account.Id, string.Empty, string.Empty, string.Empty, null, Draft: new LocalDraftContent(id, account.Id, message)));

        viewModel.FormatAsHtml.Should().BeTrue();
        viewModel.EditorRequest!.Html.Should().Be("<b>hello</b>");
    }

    /// <summary>
    /// Verifies two attachments with the same name both survive reopening a draft.
    /// </summary>
    [Fact]
    public void Constructor_LocalDraftWithSameNamedAttachments_KeepsBoth()
    {
        var account = TestData.Account();
        var id = Guid.NewGuid();
        var message = new OutgoingMessage
        {
            Attachments =
            [
                new OutgoingAttachment("a.txt", "text/plain", new byte[] { 1 }),
                new OutgoingAttachment("a.txt", "text/plain", new byte[] { 2 }),
            ],
        };
        var viewModel = new ComposeViewModel(
            new FakeDispatcher(),
            new FakeDialogService(),
            TestLocalizer.English(),
            [account],
            new ComposeRequest(ComposeMode.New, account.Id, string.Empty, string.Empty, string.Empty, null, Draft: new LocalDraftContent(id, account.Id, message)));
        var folder = Path.GetDirectoryName(viewModel.Attachments[0].Path)!;
        try
        {
            viewModel.Attachments.Should().HaveCount(2);
            viewModel.Attachments.Select(a => a.Path).Distinct().Should().HaveCount(2);
            viewModel.Attachments.Select(a => File.ReadAllBytes(a.Path)[0]).Should().BeEquivalentTo(new byte[] { 1, 2 });
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    /// <summary>
    /// Verifies a draft that is open in a compose window is not deleted from the list.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task DeleteCommand_DraftOpenInAWindow_IsRefused()
    {
        var drafts = new List<LocalDraftSummary>();
        var scenario = CreateScenario(drafts);
        var id = Guid.NewGuid();
        drafts.Add(new(id, scenario.Account.Id, "Plans", string.Empty, DateTimeOffset.UtcNow));
        scenario.Dialogs.ConfirmResult = true;
        scenario.Dialogs.OpenLocalDrafts.Add(id);
        await scenario.StartAsync();
        scenario.ViewModel.SelectedNode = scenario.ViewModel.LocalDraftsNode;
        await scenario.ViewModel.WhenIdleAsync();
        var page = scenario.ViewModel.LocalDraftsPage!;

        await page.DeleteCommand.ExecuteAsync(page.Rows[0]);

        scenario.Dispatcher.Sent<DiscardDraftCommand>().Should().BeEmpty();
        scenario.Dialogs.Confirmations.Should().BeEmpty();
        scenario.ViewModel.StatusText.Should().NotBeEmpty();
    }
}
