using AwesomeAssertions;
using Mediator;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Swiftlet.Desktop.Localization;
using Swiftlet.Application.Abstractions;
using Swiftlet.Application.Accounts;
using Swiftlet.Application.Contacts;
using Swiftlet.Application.Labels;
using Swiftlet.Application.Messages;
using Swiftlet.Application.Queries;
using Swiftlet.Application.Sync;
using Swiftlet.Desktop.Services;
using Swiftlet.Desktop.ViewModels.Main;
using Swiftlet.Domain.Accounts;
using Swiftlet.Domain.Folders;
using Swiftlet.Domain.Labels;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests for <see cref="MainWindowViewModel"/> using a fake dispatcher and fake dialogs.
/// </summary>
public class MainWindowViewModelTests
{
    /// <summary>
    /// A fully wired view model with one account, an Inbox with two messages and a Sent folder.
    /// </summary>
    internal sealed class Scenario
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="Scenario"/> class.
        /// </summary>
        /// <param name="hasAccount">Whether the account exists from the start.</param>
        /// <param name="withAi">Whether the AI panel exists, with AI switched on and set up.</param>
        /// <param name="colorModeSource">The source the message bodies follow instead of <see cref="ColorMode"/>; optional.</param>
        /// <param name="unifiedInboxCollapsed">Whether the unified inbox was left folded in an earlier run.</param>
        public Scenario(bool hasAccount = true, bool withAi = false, IColorModeSource? colorModeSource = null, bool unifiedInboxCollapsed = false)
        {
            SidebarTreeState.IsUnifiedInboxCollapsed = unifiedInboxCollapsed;
            HasAccount = hasAccount;
            Account = TestData.Account();
            Inbox = TestData.Folder(Account, "INBOX", FolderRole.Inbox);
            Sent = TestData.Folder(Account, "Sent", FolderRole.Sent);
            Messages = [TestData.Message(Account, Inbox, 1, "Hello 1"), TestData.Message(Account, Inbox, 2, "Hello 2")];

            Work = Label.Create("Work", "#E53935");
            Dispatcher.On<GetContactNamesQuery>(_ => (IReadOnlyDictionary<string, ContactName>)ContactNames.ToDictionary(
                pair => pair.Key, pair => new ContactName(pair.Value, string.Empty), StringComparer.OrdinalIgnoreCase));
            Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)new List<Label> { Work });
            Dispatcher.On<GetUnifiedInboxQuery>(_ => HasAccount ? Messages.OrderByDescending(m => m.SentAt).ToList() : []);
            Dispatcher.On<GetMessagesByLabelQuery>(q => Messages.Where(m => m.Labels.Any(l => l.Id == q.LabelId)).ToList());
            Dispatcher.On<GetAccountsQuery>(_ => HasAccount ? new List<MailAccount> { Account } : []);
            Dispatcher.On<GetFoldersQuery>(q => q.AccountId == Account.Id ? new List<MailFolder> { Sent, Inbox } : []);
            Dispatcher.On<GetUnreadCountsQuery>(_ => (IReadOnlyDictionary<Guid, int>)Messages
                .Where(m => !m.IsRead)
                .GroupBy(m => m.FolderId)
                .ToDictionary(g => g.Key, g => g.Count()));
            Dispatcher.On<GetFolderMessageCountsQuery>(_ => (IReadOnlyList<FolderMessageCount>)Messages
                .GroupBy(m => m.FolderId)
                .Select(g => new FolderMessageCount(g.Key, g.Count(), g.Count(m => !m.IsRead)))
                .ToList());
            Dispatcher.On<GetLabelStatsQuery>(_ => new LabelStats(Messages.SelectMany(m =>
                m.Labels.Select(l => new LabeledMessageState(l.Id, m.Id, m.IsRead)))));
            Dispatcher.On<GetAccountSyncStatusQuery>(_ => SyncStatus);
            Dispatcher.On<GetMessagesQuery>(q => q.FolderId == Inbox.Id ? Messages.OrderByDescending(m => m.SentAt).ToList() : []);
            Dispatcher.On<SearchMessagesQuery>(q => Messages.Where(m => m.Subject.Contains(q.Criteria.Text, StringComparison.Ordinal)).ToList());
            Dispatcher.On<SetMessageReadCommand>(_ => Unit.Value);
            Dispatcher.On<SetMessageFlaggedCommand>(_ => Unit.Value);
            Dispatcher.On<SetMessageLabelCommand>(_ => Unit.Value);
            Dispatcher.On<SyncAccountCommand>(_ => new SyncResult(2, 1, []));
            Dispatcher.On<SyncFolderCommand>(_ => new FolderSyncResult(0, false));
            Localizer = TestLocalizer.Chinese();
            Swiftlet.Desktop.ViewModels.Ai.AiAssistViewModel? aiAssist = null;
            if (withAi)
            {
                var ai = new Swiftlet.Application.Ai.DisabledAiSettings();
                ai.SetAi(AiAssistViewModelTests.Ready());
                aiAssist = new(Dispatcher, Dialogs, Localizer, ai, UiThread);
            }

            ViewModel = new MainWindowViewModel(
                Dispatcher,
                Dialogs,
                Localizer,
                SyncEvents,
                UiThread,
                RemoteImageRules,
                Logger,
                Clock,
                new Swiftlet.Desktop.Services.ContactDirectory(Dispatcher, settings: Settings),
                aiAssist,
                colorModeSource ?? ColorMode,
                SidebarTreeState,
                Settings);
        }

        /// <summary>
        /// Gets the remembered fold state of the sidebar tree.
        /// </summary>
        public FakeSidebarTreeState SidebarTreeState { get; } = new();

        /// <summary>
        /// Gets the theme the message bodies follow; light until a test changes it.
        /// </summary>
        public FakeColorModeSource ColorMode { get; } = new();

        /// <summary>
        /// Gets the settings the view model and the contact names follow.
        /// </summary>
        public FakeAppSettings Settings { get; } = new();

        /// <summary>
        /// Gets the clock of the view model.
        /// </summary>
        public FakeClock Clock { get; } = new();

        /// <summary>
        /// Gets the localizer, fixed to Simplified Chinese until a test switches it.
        /// </summary>
        public LocalizationManager Localizer { get; }

        /// <summary>
        /// Gets or sets a value indicating whether the account exists.
        /// </summary>
        public bool HasAccount { get; set; }

        /// <summary>
        /// Gets the address book, as address and contact name.
        /// </summary>
        public Dictionary<string, string> ContactNames { get; } = [];

        /// <summary>
        /// Gets the dispatcher.
        /// </summary>
        public FakeDispatcher Dispatcher { get; } = new();

        /// <summary>
        /// Gets or sets the sync status of the account.
        /// </summary>
        public AccountSyncStatus SyncStatus { get; set; } = AccountSyncStatus.Unknown;

        /// <summary>
        /// Gets the sync notification source.
        /// </summary>
        public FakeSyncEvents SyncEvents { get; } = new();

        /// <summary>
        /// Gets the UI-thread marshaller.
        /// </summary>
        public FakeUiThread UiThread { get; } = new();

        /// <summary>
        /// Gets the logger of the view model.
        /// </summary>
        public ListLogger<MainWindowViewModel> Logger { get; } = new();

        /// <summary>
        /// Gets the saved remote image rules.
        /// </summary>
        public FakeRemoteImageRules RemoteImageRules { get; } = new();

        /// <summary>
        /// Gets the dialogs.
        /// </summary>
        public FakeDialogService Dialogs { get; } = new();

        /// <summary>
        /// Gets the account.
        /// </summary>
        public MailAccount Account { get; }

        /// <summary>
        /// Gets the Inbox.
        /// </summary>
        public MailFolder Inbox { get; }

        /// <summary>
        /// Gets the Sent folder.
        /// </summary>
        public MailFolder Sent { get; }

        /// <summary>
        /// Gets the label returned by the labels query.
        /// </summary>
        public Label Work { get; }

        /// <summary>
        /// Gets the Inbox messages.
        /// </summary>
        public List<MailMessage> Messages { get; }

        /// <summary>
        /// Gets the view model under test.
        /// </summary>
        public MainWindowViewModel ViewModel { get; }

        /// <summary>
        /// Initializes the view model and waits until it is idle.
        /// </summary>
        /// <returns>A task that completes when initialization is done.</returns>
        public async Task StartAsync()
        {
            await ViewModel.InitializeAsync();
            await ViewModel.WhenIdleAsync();
        }

        /// <summary>
        /// Initializes the view model, opens the Inbox folder and waits until it is idle.
        /// </summary>
        /// <returns>A task that completes when the Inbox is shown.</returns>
        public async Task StartInInboxAsync()
        {
            await StartAsync();
            ViewModel.SelectedNode = ViewModel.Accounts[0].Folders.Single(f => f.Folder.Id == Inbox.Id);
            await ViewModel.WhenIdleAsync();
        }
    }

    /// <summary>
    /// Labels are listed below one "Labels" section, sorted by name.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task Reload_SeveralLabels_AreSortedBelowOneSection()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)new List<Label>
        {
            Label.Create("Work", "#E53935"),
            Label.Create("Travel", "#1E88E5"),
        });

        await scenario.StartAsync();

        var section = scenario.ViewModel.LabelSection.Should().NotBeNull().And.Subject.As<LabelSectionNodeViewModel>();
        scenario.ViewModel.TreeRoots.Should().Contain(section);
        section.Children.Select(c => c.DisplayName).Should().Equal("Travel", "Work");
    }

    /// <summary>
    /// Verifies the "Labels" section stays last in the tree when there are no labels, and fills when one is created.
    /// </summary>
    [Fact]
    public async Task StartAsync_NoLabels_KeepsEmptyLabelSection()
    {
        var scenario = new Scenario();
        var stored = new List<Label>();
        scenario.Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)stored.ToList());

        await scenario.StartAsync();

        var section = scenario.ViewModel.LabelSection.Should().NotBeNull().And.Subject.As<LabelSectionNodeViewModel>();
        section.Children.Should().BeEmpty();
        scenario.ViewModel.TreeRoots[^1].Should().BeSameAs(section);

        stored.Add(Label.Create("Work", "#E53935"));
        await scenario.ViewModel.RefreshAsync();

        scenario.ViewModel.LabelSection!.Children.Select(c => c.DisplayName).Should().Equal("Work");
        scenario.ViewModel.TreeRoots.Count(r => r is LabelSectionNodeViewModel).Should().Be(1);
    }

    /// <summary>
    /// A slash in a label name puts the label below a group made of the part before it.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task Reload_SlashInName_NestsTheLabel()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)new List<Label>
        {
            Label.Create("Work/Projects", "#E53935"),
            Label.Create("Work/Invoices", "#1E88E5"),
        });

        await scenario.StartAsync();

        var group = scenario.ViewModel.LabelSection!.Children.Should().ContainSingle().Which.Should().BeOfType<LabelGroupNodeViewModel>().Which;
        group.DisplayName.Should().Be("Work");
        group.Children.Select(c => c.DisplayName).Should().Equal("Invoices", "Projects");
        scenario.ViewModel.LabelNodes.Select(n => n.Name).Should().BeEquivalentTo("Work/Projects", "Work/Invoices");
    }

    /// <summary>
    /// Folding a group is remembered, and a rebuilt tree restores it.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task LabelGroup_FoldedByUser_IsRememberedAndRestored()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)new List<Label> { Label.Create("Work/Projects", "#E53935") });
        await scenario.StartAsync();

        scenario.ViewModel.LabelSection!.Children.Single().IsExpanded = false;

        scenario.SidebarTreeState.CollapsedLabelGroups.Should().BeEquivalentTo("Work");
        var restored = LabelTreeBuilder.Build(
            [Label.Create("Work/Projects", "#E53935")], "Labels", scenario.SidebarTreeState.CollapsedLabelGroups);
        restored.Children.Single().IsExpanded.Should().BeFalse();
        restored.IsExpanded.Should().BeTrue();
    }

    /// <summary>
    /// The unified inbox starts the way it was left, and applying that state saves nothing.
    /// </summary>
    /// <param name="collapsed">Whether it was left folded.</param>
    /// <returns>A task that completes when the test is done.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnifiedInbox_Start_RestoresStoredFoldState(bool collapsed)
    {
        var scenario = new Scenario(unifiedInboxCollapsed: collapsed);

        await scenario.StartAsync();

        scenario.ViewModel.UnifiedInbox.IsExpanded.Should().Be(!collapsed);
        scenario.SidebarTreeState.UnifiedInboxSaves.Should().Be(0);
    }

    /// <summary>
    /// Folding and unfolding the unified inbox is remembered.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task UnifiedInbox_FoldedAndUnfoldedByUser_IsRemembered()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();

        scenario.ViewModel.UnifiedInbox.IsExpanded = false;
        var afterFold = scenario.SidebarTreeState.IsUnifiedInboxCollapsed;
        scenario.ViewModel.UnifiedInbox.IsExpanded = true;

        afterFold.Should().BeTrue();
        scenario.SidebarTreeState.IsUnifiedInboxCollapsed.Should().BeFalse();
    }

    /// <summary>
    /// Selecting a group lists no messages.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SelectedNode_LabelGroup_ListsNothing()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)new List<Label> { Label.Create("Work/Projects", "#E53935") });
        await scenario.StartAsync();

        scenario.ViewModel.SelectedNode = scenario.ViewModel.LabelSection!.Children.Single();
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.Messages.Should().BeEmpty();
        scenario.Dispatcher.Sent<GetMessagesByLabelQuery>().Should().BeEmpty();
    }

    /// <summary>
    /// The context menu lists every label and ticks the ones all selected messages carry.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task RefreshLabelTargets_SeveralMessages_TicksOnlyLabelsAllCarry()
    {
        var scenario = new Scenario();
        var other = Label.Create("Other", "#1E88E5");
        scenario.Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)new List<Label> { other, scenario.Work });
        scenario.Messages[0].AddLabel(scenario.Work);
        scenario.Messages[1].AddLabel(scenario.Work);
        scenario.Messages[0].AddLabel(other);
        await scenario.StartAsync();
        foreach (var message in scenario.ViewModel.Messages)
        {
            scenario.ViewModel.SelectedMessages.Add(message);
        }

        scenario.ViewModel.RefreshLabelTargets();

        scenario.ViewModel.LabelTargets.Select(t => (t.Name, t.IsAssigned)).Should().Equal(
            ("Other", false), ("Work", true), (scenario.Localizer["Labels_Manage"], false));
        scenario.ViewModel.LabelTargets[^1].IsManage.Should().BeTrue();
        scenario.ViewModel.CanLabel.Should().BeTrue();
    }

    /// <summary>
    /// Without a selected message the "Labels" submenu stays empty and disabled.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task RefreshLabelTargets_NothingSelected_IsEmpty()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessage = null;

        scenario.ViewModel.RefreshLabelTargets();

        scenario.ViewModel.LabelTargets.Should().BeEmpty();
        scenario.ViewModel.CanLabel.Should().BeFalse();
    }

    /// <summary>
    /// Choosing a label that not every selected message carries adds it to the others.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ApplyLabelToSelection_NotAllCarryIt_AddsItToTheOthers()
    {
        var scenario = new Scenario();
        scenario.Messages[0].AddLabel(scenario.Work);
        await scenario.StartAsync();
        foreach (var message in scenario.ViewModel.Messages)
        {
            scenario.ViewModel.SelectedMessages.Add(message);
        }

        scenario.ViewModel.RefreshLabelTargets();
        await scenario.ViewModel.ApplyLabelToSelectionCommand.ExecuteAsync(scenario.ViewModel.LabelTargets[0]);

        var sent = scenario.Dispatcher.Sent<SetMessageLabelCommand>().Should().ContainSingle().Which;
        sent.MessageId.Should().Be(scenario.Messages[1].Id);
        sent.Assigned.Should().BeTrue();
        scenario.ViewModel.Messages.Should().OnlyContain(m => m.HasLabels);
    }

    /// <summary>
    /// Choosing a label that every selected message carries removes it from all of them.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ApplyLabelToSelection_AllCarryIt_RemovesItFromAll()
    {
        var scenario = new Scenario();
        scenario.Messages[0].AddLabel(scenario.Work);
        scenario.Messages[1].AddLabel(scenario.Work);
        await scenario.StartAsync();
        foreach (var message in scenario.ViewModel.Messages)
        {
            scenario.ViewModel.SelectedMessages.Add(message);
        }

        scenario.ViewModel.RefreshLabelTargets();
        await scenario.ViewModel.ApplyLabelToSelectionCommand.ExecuteAsync(scenario.ViewModel.LabelTargets[0]);

        scenario.Dispatcher.Sent<SetMessageLabelCommand>().Should().HaveCount(2).And.OnlyContain(c => !c.Assigned);
        scenario.ViewModel.Messages.Should().OnlyContain(m => !m.HasLabels);
    }

    /// <summary>
    /// The menu stays open after a choice, so choosing the same entry again undoes it, and the entry follows the state.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ApplyLabelToSelection_ChosenTwiceWithoutReopening_TogglesBackAndForth()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        foreach (var message in scenario.ViewModel.Messages)
        {
            scenario.ViewModel.SelectedMessages.Add(message);
        }

        scenario.ViewModel.RefreshLabelTargets();
        var entry = scenario.ViewModel.LabelTargets[0];

        await scenario.ViewModel.ApplyLabelToSelectionCommand.ExecuteAsync(entry);
        entry.IsAssigned.Should().BeTrue();
        scenario.ViewModel.Messages.Should().OnlyContain(m => m.HasLabels);

        await scenario.ViewModel.ApplyLabelToSelectionCommand.ExecuteAsync(entry);
        entry.IsAssigned.Should().BeFalse();
        scenario.ViewModel.Messages.Should().OnlyContain(m => !m.HasLabels);
    }

    /// <summary>
    /// Several labels can be chosen one after the other without rebuilding the menu entries.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ApplyLabelToSelection_TwoDifferentLabels_BothApplyAndEntriesStayTheSame()
    {
        var scenario = new Scenario();
        var other = Label.Create("Other", "#1E88E5");
        scenario.Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)new List<Label> { other, scenario.Work });
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessages.Add(scenario.ViewModel.Messages[0]);

        scenario.ViewModel.RefreshLabelTargets();
        var entries = scenario.ViewModel.LabelTargets.ToList();
        await scenario.ViewModel.ApplyLabelToSelectionCommand.ExecuteAsync(entries[0]);
        await scenario.ViewModel.ApplyLabelToSelectionCommand.ExecuteAsync(entries[1]);

        scenario.ViewModel.LabelTargets.Should().Equal(entries);
        entries.Take(2).Should().OnlyContain(e => e.IsAssigned);
        scenario.Dispatcher.Sent<SetMessageLabelCommand>().Should().HaveCount(2).And.OnlyContain(c => c.Assigned);
    }

    /// <summary>
    /// With a partly labelled selection the first choice labels everything and the next one removes it from all, the
    /// entry following each result.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ApplyLabelToSelection_PartlyLabelled_AddsToAllThenRemovesFromAll()
    {
        var scenario = new Scenario();
        scenario.Messages[0].AddLabel(scenario.Work);
        await scenario.StartAsync();
        foreach (var message in scenario.ViewModel.Messages)
        {
            scenario.ViewModel.SelectedMessages.Add(message);
        }

        scenario.ViewModel.RefreshLabelTargets();
        var entry = scenario.ViewModel.LabelTargets[0];
        entry.IsAssigned.Should().BeFalse();

        await scenario.ViewModel.ApplyLabelToSelectionCommand.ExecuteAsync(entry);
        entry.IsAssigned.Should().BeTrue();
        scenario.ViewModel.Messages.Should().OnlyContain(m => m.HasLabels);

        await scenario.ViewModel.ApplyLabelToSelectionCommand.ExecuteAsync(entry);
        entry.IsAssigned.Should().BeFalse();
        scenario.ViewModel.Messages.Should().OnlyContain(m => !m.HasLabels);
    }

    /// <summary>
    /// When one message fails, the entry is not ticked, because not every selected message carries the label.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ApplyLabelToSelection_OneFails_EntryStaysUnticked()
    {
        var scenario = new Scenario();
        var failing = scenario.Messages[0].Id;
        scenario.Dispatcher.On<SetMessageLabelCommand>(c => c.MessageId == failing ? throw new InvalidOperationException("boom") : Unit.Value);
        await scenario.StartAsync();
        foreach (var message in scenario.ViewModel.Messages)
        {
            scenario.ViewModel.SelectedMessages.Add(message);
        }

        scenario.ViewModel.RefreshLabelTargets();
        var entry = scenario.ViewModel.LabelTargets[0];
        await scenario.ViewModel.ApplyLabelToSelectionCommand.ExecuteAsync(entry);

        entry.IsAssigned.Should().BeFalse();
        scenario.ViewModel.CanLabel.Should().BeTrue();
    }

    /// <summary>
    /// Unticking the label in its own view removes the selected messages from the list, and then nothing is left for the
    /// open menu to act on: the entries are cleared and the menu is asked to close.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ApplyLabelToSelection_UntickedInLabelView_ClearsEntriesAndClosesMenu()
    {
        var scenario = new Scenario();
        scenario.Messages[0].AddLabel(scenario.Work);
        scenario.Messages[1].AddLabel(scenario.Work);
        await scenario.StartAsync();
        scenario.ViewModel.SelectedNode = scenario.ViewModel.LabelNodes.Single();
        await scenario.ViewModel.WhenIdleAsync();
        foreach (var message in scenario.ViewModel.Messages)
        {
            scenario.ViewModel.SelectedMessages.Add(message);
        }

        var closeRequests = 0;
        scenario.ViewModel.MessageMenuCloseRequested += (_, _) => closeRequests++;
        scenario.ViewModel.RefreshLabelTargets();
        await scenario.ViewModel.ApplyLabelToSelectionCommand.ExecuteAsync(scenario.ViewModel.LabelTargets[0]);

        scenario.ViewModel.Messages.Should().BeEmpty();
        scenario.ViewModel.LabelTargets.Should().BeEmpty();
        scenario.ViewModel.CanLabel.Should().BeFalse();
        closeRequests.Should().Be(1);
    }

    /// <summary>
    /// If a reload replaced the messages under the open menu, a click changes nothing and the menu is asked to close
    /// instead of leaving entries that describe a selection that is gone.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ApplyLabelToSelection_SelectionGoneWhileMenuOpen_DoesNothingAndClosesMenu()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        foreach (var message in scenario.ViewModel.Messages)
        {
            scenario.ViewModel.SelectedMessages.Add(message);
        }

        scenario.ViewModel.RefreshLabelTargets();
        var entry = scenario.ViewModel.LabelTargets[0];
        scenario.ViewModel.Messages.Clear();
        var closeRequests = 0;
        scenario.ViewModel.MessageMenuCloseRequested += (_, _) => closeRequests++;

        await scenario.ViewModel.ApplyLabelToSelectionCommand.ExecuteAsync(entry);

        scenario.Dispatcher.Sent<SetMessageLabelCommand>().Should().BeEmpty();
        scenario.ViewModel.LabelTargets.Should().BeEmpty();
        closeRequests.Should().Be(1);
    }

    /// <summary>
    /// Choosing a second label while the first is still being saved is not dropped: the command stays available and the
    /// changes run one after the other.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ApplyLabelToSelection_SecondLabelWhileFirstRuns_IsNotDropped()
    {
        var scenario = new Scenario();
        var other = Label.Create("Other", "#1E88E5");
        scenario.Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)new List<Label> { other, scenario.Work });
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Dispatcher.OnAsync<SetMessageLabelCommand>(async (c, _) =>
        {
            if (c.LabelId == other.Id)
            {
                await release.Task;
            }

            return Unit.Value;
        });
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessages.Add(scenario.ViewModel.Messages[0]);
        scenario.ViewModel.RefreshLabelTargets();
        var entries = scenario.ViewModel.LabelTargets.ToList();

        var first = scenario.ViewModel.ApplyLabelToSelectionCommand.ExecuteAsync(entries[0]);
        scenario.ViewModel.ApplyLabelToSelectionCommand.CanExecute(entries[1]).Should().BeTrue();
        var second = scenario.ViewModel.ApplyLabelToSelectionCommand.ExecuteAsync(entries[1]);
        release.SetResult();
        await Task.WhenAll(first, second);

        entries.Take(2).Should().OnlyContain(e => e.IsAssigned);
        scenario.Dispatcher.Sent<SetMessageLabelCommand>().Should().HaveCount(2);
    }

    /// <summary>
    /// A failing message does not stop the others, and the status line reports the failure.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ApplyLabelToSelection_OneFails_ContinuesAndReports()
    {
        var scenario = new Scenario();
        var failing = scenario.Messages[0].Id;
        scenario.Dispatcher.On<SetMessageLabelCommand>(c => c.MessageId == failing ? throw new InvalidOperationException("boom") : Unit.Value);
        await scenario.StartAsync();
        foreach (var message in scenario.ViewModel.Messages)
        {
            scenario.ViewModel.SelectedMessages.Add(message);
        }

        scenario.ViewModel.RefreshLabelTargets();
        await scenario.ViewModel.ApplyLabelToSelectionCommand.ExecuteAsync(scenario.ViewModel.LabelTargets[0]);

        scenario.Dispatcher.Sent<SetMessageLabelCommand>().Should().HaveCount(2);
        scenario.ViewModel.Messages.Count(m => m.HasLabels).Should().Be(1);
        scenario.ViewModel.StatusText.Should().Be(scenario.Localizer["Error_SetLabel"]);
    }

    /// <summary>
    /// Editing a label sends the changed name and color.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task EditLabelNode_Saved_SendsUpdateLabelCommand()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<UpdateLabelCommand>(_ => Unit.Value);
        await scenario.StartAsync();
        scenario.Dialogs.EditLabelResult = new Swiftlet.Desktop.ViewModels.LabelEdit("Job", "#1E88E5");

        await scenario.ViewModel.EditLabelNodeCommand.ExecuteAsync(scenario.ViewModel.LabelNodes.Single());

        scenario.Dialogs.EditLabelCalls.Should().Equal(("Work", "#E53935"));
        var sent = scenario.Dispatcher.Sent<UpdateLabelCommand>().Should().ContainSingle().Which;
        sent.LabelId.Should().Be(scenario.Work.Id);
        sent.Name.Should().Be("Job");
        sent.Color.Should().Be("#1E88E5");
    }

    /// <summary>
    /// A cancelled or unchanged edit sends nothing.
    /// </summary>
    /// <param name="unchanged"><see langword="true"/> to save the dialog without a change, <see langword="false"/> to cancel it.</param>
    /// <returns>A task that completes when the test is done.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditLabelNode_CancelledOrUnchanged_SendsNothing(bool unchanged)
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        scenario.Dialogs.EditLabelResult = unchanged ? new Swiftlet.Desktop.ViewModels.LabelEdit("Work", "#e53935") : null;

        await scenario.ViewModel.EditLabelNodeCommand.ExecuteAsync(scenario.ViewModel.LabelNodes.Single());

        scenario.Dispatcher.Sent<UpdateLabelCommand>().Should().BeEmpty();
    }

    /// <summary>
    /// A refused edit, such as a duplicate name, is reported in the status line.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task EditLabelNode_Refused_ReportsDuplicate()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<UpdateLabelCommand>(_ => throw new InvalidOperationException("exists"));
        await scenario.StartAsync();
        scenario.Dialogs.EditLabelResult = new Swiftlet.Desktop.ViewModels.LabelEdit("Job", "#1E88E5");

        await scenario.ViewModel.EditLabelNodeCommand.ExecuteAsync(scenario.ViewModel.LabelNodes.Single());

        scenario.ViewModel.StatusText.Should().Be(scenario.Localizer["Labels_ErrorDuplicate"]);
    }

    /// <summary>
    /// Deleting a label needs a confirmation, and a refusal sends nothing.
    /// </summary>
    /// <param name="confirmed">Whether the user confirms.</param>
    /// <returns>A task that completes when the test is done.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteLabelNode_Confirmation_DecidesWhetherItIsSent(bool confirmed)
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<DeleteLabelCommand>(_ => Unit.Value);
        await scenario.StartAsync();
        scenario.Dialogs.ConfirmResult = confirmed;

        await scenario.ViewModel.DeleteLabelNodeCommand.ExecuteAsync(scenario.ViewModel.LabelNodes.Single());

        scenario.Dialogs.Confirmations.Should().ContainSingle().Which.Message.Should().Contain("Work");
        scenario.Dispatcher.Sent<DeleteLabelCommand>().Count.Should().Be(confirmed ? 1 : 0);
    }

    /// <summary>
    /// Deleting the label that is shown leaves its view for the unified inbox.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task DeleteLabelNode_ShownLabel_FallsBackToUnifiedInbox()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<DeleteLabelCommand>(_ =>
        {
            // The labels are gone from the store once the delete has been sent.
            scenario.Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)new List<Label>());
            return Unit.Value;
        });
        await scenario.StartAsync();
        scenario.ViewModel.SelectedNode = scenario.ViewModel.LabelNodes.Single();
        await scenario.ViewModel.WhenIdleAsync();
        scenario.Dialogs.ConfirmResult = true;

        await scenario.ViewModel.DeleteLabelNodeCommand.ExecuteAsync(scenario.ViewModel.LabelNodes.Single());
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.LabelNodes.Should().BeEmpty();
        scenario.ViewModel.SelectedNode.Should().BeSameAs(scenario.ViewModel.UnifiedInbox);
    }

    /// <summary>
    /// Renaming a group asks with the group path and no color, then sends the new path.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task RenameLabelGroup_Saved_SendsRenameLabelGroupCommand()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)new List<Label> { Label.Create("Work/Projects", "#E53935") });
        scenario.Dispatcher.On<RenameLabelGroupCommand>(_ => 1);
        await scenario.StartAsync();
        scenario.Dialogs.EditLabelResult = new Swiftlet.Desktop.ViewModels.LabelEdit("Job", null);
        var group = scenario.ViewModel.LabelSection!.Children.OfType<LabelGroupNodeViewModel>().Single();

        await scenario.ViewModel.RenameLabelGroupCommand.ExecuteAsync(group);

        scenario.Dialogs.EditLabelCalls.Should().Equal(("Work", (string?)null));
        var sent = scenario.Dispatcher.Sent<RenameLabelGroupCommand>().Should().ContainSingle().Which;
        sent.OldPath.Should().Be("Work");
        sent.NewPath.Should().Be("Job");
    }

    /// <summary>
    /// Keeping the same group path sends nothing.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task RenameLabelGroup_SameName_SendsNothing()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)new List<Label> { Label.Create("Work/Projects", "#E53935") });
        await scenario.StartAsync();
        scenario.Dialogs.EditLabelResult = new Swiftlet.Desktop.ViewModels.LabelEdit(" Work ", null);

        await scenario.ViewModel.RenameLabelGroupCommand.ExecuteAsync(scenario.ViewModel.LabelSection!.Children.Single());

        scenario.Dispatcher.Sent<RenameLabelGroupCommand>().Should().BeEmpty();
    }

    /// <summary>
    /// Deleting a group names its label count in the confirmation and sends the command only when confirmed.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task DeleteLabelGroup_Confirmed_NamesTheCountAndSendsTheCommand()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)new List<Label>
        {
            Label.Create("Work/A", "#E53935"),
            Label.Create("Work/B", "#1E88E5"),
        });
        scenario.Dispatcher.On<DeleteLabelGroupCommand>(_ => 2);
        await scenario.StartAsync();
        var group = scenario.ViewModel.LabelSection!.Children.Single();
        scenario.Dialogs.ConfirmResult = false;

        await scenario.ViewModel.DeleteLabelGroupCommand.ExecuteAsync(group);
        scenario.Dispatcher.Sent<DeleteLabelGroupCommand>().Should().BeEmpty();

        scenario.Dialogs.ConfirmResult = true;
        await scenario.ViewModel.DeleteLabelGroupCommand.ExecuteAsync(group);

        scenario.Dialogs.Confirmations.Last().Message.Should().Contain("Work").And.Contain("2");
        scenario.Dispatcher.Sent<DeleteLabelGroupCommand>().Should().ContainSingle().Which.Path.Should().Be("Work");
    }

    /// <summary>
    /// Without accounts the list invites adding one.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ListEmptyState_NoAccounts_IsNoAccounts()
    {
        var scenario = new Scenario(hasAccount: false);

        await scenario.StartAsync();

        scenario.ViewModel.ListEmptyState.Should().Be(EmptyState.NoAccounts);
    }

    /// <summary>
    /// An opened folder without messages says so, and a folder with messages does not.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ListEmptyState_FolderWithoutMessages_IsEmptyView()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        scenario.ViewModel.ListEmptyState.Should().Be(EmptyState.None);

        scenario.ViewModel.SelectedNode = scenario.ViewModel.Accounts[0].Folders.Single(f => f.Folder.Id == scenario.Sent.Id);
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.ListEmptyState.Should().Be(EmptyState.EmptyView);
    }

    /// <summary>
    /// A search without hits says so, and clearing it removes the notice.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ListEmptyState_SearchWithoutHits_IsNoSearchResults()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        scenario.ViewModel.SearchText = "nothing matches this";

        await scenario.ViewModel.SearchCommand.ExecuteAsync(null);

        scenario.ViewModel.ListEmptyState.Should().Be(EmptyState.NoSearchResults);
        scenario.ViewModel.SearchText = string.Empty;
        await scenario.ViewModel.SearchCommand.ExecuteAsync(null);
        scenario.ViewModel.ListEmptyState.Should().Be(EmptyState.None);
    }

    /// <summary>
    /// While a view is still loading the list does not claim to be empty.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ListEmptyState_WhileLoading_IsNone()
    {
        var scenario = new Scenario();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Dispatcher.OnAsync<GetUnifiedInboxQuery>(async (_, _) =>
        {
            await gate.Task;
            return new List<MailMessage>();
        });

        await scenario.ViewModel.InitializeAsync();

        scenario.ViewModel.ListEmptyState.Should().Be(EmptyState.None);
        gate.SetResult();
        await scenario.ViewModel.WhenIdleAsync();
        scenario.ViewModel.ListEmptyState.Should().Be(EmptyState.EmptyView);
    }

    /// <summary>
    /// A failed load does not claim the view is empty.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ListEmptyState_LoadFails_IsNone()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<GetUnifiedInboxQuery>(_ => throw new IOException("db locked"));

        await scenario.StartAsync();

        scenario.ViewModel.ListEmptyState.Should().Be(EmptyState.None);
    }

    /// <summary>
    /// Deleting the last message leaves the empty notice.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ListEmptyState_LastMessageDeleted_IsEmptyView()
    {
        var scenario = new Scenario();
        scenario.Dialogs.ConfirmResult = true;
        scenario.Dispatcher.On<DeleteMessagesCommand>(c =>
        {
            scenario.Messages.Clear();
            return c.Messages.Count;
        });
        await scenario.StartAsync();
        foreach (var item in scenario.ViewModel.Messages)
        {
            scenario.ViewModel.SelectedMessages.Add(item);
        }

        await scenario.ViewModel.DeleteSelectedCommand.ExecuteAsync(null);

        scenario.ViewModel.ListEmptyState.Should().Be(EmptyState.EmptyView);
    }

    /// <summary>
    /// A reload shows the unread count on each folder, the inbox count on its account, and the inbox sum on the unified
    /// inbox.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task Reload_WithUnread_SetsFolderAndUnifiedCounts()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<GetUnreadCountsQuery>(_ => (IReadOnlyDictionary<Guid, int>)new Dictionary<Guid, int>
        {
            [scenario.Inbox.Id] = 12,
            [scenario.Sent.Id] = 3,
        });

        await scenario.StartAsync();

        var folders = scenario.ViewModel.Accounts[0].Folders;
        folders.Single(f => f.Folder.Id == scenario.Inbox.Id).UnreadCount.Should().Be(12);
        folders.Single(f => f.Folder.Id == scenario.Sent.Id).UnreadCount.Should().Be(3);
        scenario.ViewModel.Accounts[0].UnreadCount.Should().Be(12, "only the inbox counts for the account");
        scenario.ViewModel.UnifiedInbox.UnreadCount.Should().Be(12);
    }

    /// <summary>
    /// Marking a read message unread keeps it selected and unread, and raises the counts.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task MarkSelectedUnread_ReadSelection_MarksOnlyReadMessagesAndRaisesCounts()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<SetMessageReadCommand>(c =>
        {
            scenario.Messages.Single(m => m.Id == c.MessageId).SetRead(c.IsRead);
            return Unit.Value;
        });
        await scenario.StartAsync();
        var read = scenario.ViewModel.Messages[0];
        var unread = scenario.ViewModel.Messages[1];
        scenario.ViewModel.SelectedMessage = read;
        scenario.ViewModel.SelectedMessages.Add(read);
        scenario.ViewModel.SelectedMessages.Add(unread);
        await scenario.ViewModel.WhenIdleAsync();
        scenario.ViewModel.MarkSelectedUnreadCommand.CanExecute(null).Should().BeTrue();

        await scenario.ViewModel.MarkSelectedUnreadCommand.ExecuteAsync(null);
        await scenario.ViewModel.WhenIdleAsync();

        scenario.Dispatcher.Sent<SetMessageReadCommand>().Where(c => !c.IsRead)
            .Should().ContainSingle().Which.MessageId.Should().Be(read.Id);
        scenario.ViewModel.SelectedMessage.Should().BeSameAs(read);
        read.IsUnread.Should().BeTrue();
        scenario.ViewModel.UnifiedInbox.UnreadCount.Should().Be(2);
        scenario.ViewModel.MarkSelectedUnreadCommand.CanExecute(null).Should().BeFalse();
    }

    /// <summary>
    /// The entry is unavailable while nothing that is read is selected.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task MarkSelectedUnread_NothingReadSelected_CannotExecute()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        scenario.ViewModel.MarkSelectedUnreadCommand.CanExecute(null).Should().BeFalse();

        scenario.ViewModel.SelectedMessages.Add(scenario.ViewModel.Messages[1]);

        scenario.ViewModel.MarkSelectedUnreadCommand.CanExecute(null).Should().BeFalse();
    }

    /// <summary>
    /// A failure to mark a message unread is shown and the message stays read.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task MarkSelectedUnread_Fails_KeepsMessageReadAndShowsError()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<SetMessageReadCommand>(c => c.IsRead ? Unit.Value : throw new IOException("disk full"));
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];
        scenario.ViewModel.SelectedMessage = item;
        await scenario.ViewModel.WhenIdleAsync();

        await scenario.ViewModel.MarkSelectedUnreadCommand.ExecuteAsync(null);

        item.IsRead.Should().BeTrue();
        scenario.ViewModel.StatusText.Should().Contain("disk full").And.Contain("标记未读失败");
    }

    /// <summary>
    /// A message selected by a right-click stays unread; clicking it afterwards opens it and marks it read.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SelectByRightClick_UnreadMessage_StaysUnreadUntilClicked()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];

        scenario.ViewModel.BeginContextSelection(item);
        scenario.ViewModel.SelectedMessage = item;
        await scenario.ViewModel.WhenIdleAsync();

        item.IsUnread.Should().BeTrue();
        scenario.Dispatcher.Sent<SetMessageReadCommand>().Should().BeEmpty();

        scenario.ViewModel.OpenClickedMessage(item);
        await scenario.ViewModel.WhenIdleAsync();

        item.IsRead.Should().BeTrue();
        scenario.Dispatcher.Sent<SetMessageReadCommand>().Should().ContainSingle().Which.IsRead.Should().BeTrue();
    }

    /// <summary>
    /// A right-click only affects the selection it causes: selecting the message again later marks it read.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SelectByRightClick_SelectedAgainLater_IsMarkedRead()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];
        scenario.ViewModel.BeginContextSelection(item);
        scenario.ViewModel.SelectedMessage = item;
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[1];

        scenario.ViewModel.SelectedMessage = item;
        await scenario.ViewModel.WhenIdleAsync();

        item.IsRead.Should().BeTrue();
    }

    /// <summary>
    /// A right-click on a message that is already selected must not change what selecting it later does, and clicking a
    /// message marked unread by the user leaves it unread.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task OpenClickedMessage_MarkedUnreadByUser_StaysUnread()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];
        scenario.ViewModel.SelectedMessage = item;
        await scenario.ViewModel.WhenIdleAsync();
        await scenario.ViewModel.MarkSelectedUnreadCommand.ExecuteAsync(null);

        scenario.ViewModel.BeginContextSelection(item);
        scenario.ViewModel.OpenClickedMessage(item);
        await scenario.ViewModel.WhenIdleAsync();

        item.IsUnread.Should().BeTrue();
    }

    /// <summary>
    /// Opening an unread message lowers the counts without waiting for a reload.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SelectUnreadMessage_MarkedRead_CountsDropAtOnce()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<SetMessageReadCommand>(c =>
        {
            scenario.Messages.Single(m => m.Id == c.MessageId).SetRead(c.IsRead);
            return Unit.Value;
        });
        await scenario.StartAsync();
        scenario.ViewModel.UnifiedInbox.UnreadCount.Should().Be(2);

        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.UnifiedInbox.UnreadCount.Should().Be(1);
        scenario.ViewModel.Accounts[0].Folders.Single(f => f.Folder.Id == scenario.Inbox.Id).UnreadCount.Should().Be(1);
    }

    /// <summary>
    /// Deleting unread messages lowers the counts.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task DeleteSelected_Unread_CountsDrop()
    {
        var scenario = new Scenario();
        scenario.Dialogs.ConfirmResult = true;
        scenario.Dispatcher.On<DeleteMessagesCommand>(c =>
        {
            scenario.Messages.Clear();
            return c.Messages.Count;
        });
        await scenario.StartAsync();
        foreach (var item in scenario.ViewModel.Messages)
        {
            scenario.ViewModel.SelectedMessages.Add(item);
        }

        await scenario.ViewModel.DeleteSelectedCommand.ExecuteAsync(null);
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.UnifiedInbox.UnreadCount.Should().Be(0);
    }

    /// <summary>
    /// After a confirmed deletion the view is asked to give the keyboard focus back to the message list.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task DeleteSelected_Confirmed_RequestsMessageListFocus()
    {
        var scenario = new Scenario();
        scenario.Dialogs.ConfirmResult = true;
        scenario.Dispatcher.On<DeleteMessagesCommand>(c => c.Messages.Count);
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
        var requests = 0;
        scenario.ViewModel.MessageListFocusRequested += (_, _) => requests++;

        await scenario.ViewModel.DeleteSelectedCommand.ExecuteAsync(null);

        requests.Should().BeGreaterThan(0);
    }

    /// <summary>
    /// The first folder is listed while the unread counts are still being read.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task Reload_SlowCountQuery_DoesNotDelayTheMessageList()
    {
        var scenario = new Scenario();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Dispatcher.OnAsync<GetUnreadCountsQuery>(async (_, _) =>
        {
            await gate.Task;
            return new Dictionary<Guid, int>();
        });

        await scenario.ViewModel.InitializeAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        scenario.ViewModel.Messages.Should().HaveCount(2);
        gate.SetResult();
        await scenario.ViewModel.WhenIdleAsync();
    }

    /// <summary>
    /// A count that arrives after a newer one was shown is discarded.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task Reload_OlderCountArrivesLast_KeepsTheNewerCount()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        scenario.Dispatcher.OnAsync<GetUnreadCountsQuery>(async (_, _) =>
        {
            var first = Interlocked.Increment(ref calls) == 1;
            if (first)
            {
                entered.SetResult();
                await gate.Task;
            }

            return new Dictionary<Guid, int> { [scenario.Inbox.Id] = first ? 5 : 1 };
        });

        await scenario.ViewModel.RefreshAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await scenario.ViewModel.RefreshAsync();
        await WaitForAsync(() => scenario.ViewModel.UnifiedInbox.UnreadCount == 1);
        gate.SetResult();
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.UnifiedInbox.UnreadCount.Should().Be(1);
    }

    /// <summary>
    /// A failing count query only logs a warning; the tree and the status line are unaffected.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task Reload_CountQueryFails_TreeStillLoads()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<GetUnreadCountsQuery>(_ => throw new IOException("db locked"));

        await scenario.StartAsync();

        scenario.ViewModel.Accounts.Single().Folders.Should().HaveCount(2);
        scenario.ViewModel.Messages.Should().HaveCount(2);
        scenario.ViewModel.StatusText.Should().BeEmpty();
        scenario.Logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning);
    }

    /// <summary>
    /// The badge is empty at zero and capped for very large numbers.
    /// </summary>
    /// <param name="count">The number of unread messages.</param>
    /// <param name="expected">The badge text.</param>
    [Theory]
    [InlineData(0, "")]
    [InlineData(12, "12")]
    [InlineData(999, "999")]
    [InlineData(1000, "999+")]
    public void UnreadText_Values_AreShortened(int count, string expected)
    {
        var node = new UnifiedInboxNodeViewModel(TestLocalizer.English()) { UnreadCount = count };

        node.UnreadText.Should().Be(expected);
        node.HasUnread.Should().Be(count > 0);
    }

    /// <summary>
    /// A sync raised on a background thread refreshes exactly once, through the UI marshaller.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task AccountSynced_RaisedOnBackgroundThread_RefreshesOnceThroughMarshaller()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var before = scenario.Dispatcher.Sent<GetAccountsQuery>().Count;

        await Task.Run(() => scenario.SyncEvents.Raise(scenario.Account.Id), TestContext.Current.CancellationToken);
        await Task.WhenAll(scenario.UiThread.Invocations);

        scenario.UiThread.Invocations.Should().HaveCount(1);
        (scenario.Dispatcher.Sent<GetAccountsQuery>().Count - before).Should().Be(1);
    }

    /// <summary>
    /// A burst of syncs during a running refresh produces exactly one follow-up refresh.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task AccountSynced_BurstWhileRefreshing_ProducesOneFollowUpRefresh()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var before = scenario.Dispatcher.Sent<GetAccountsQuery>().Count;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        scenario.Dispatcher.OnAsync<GetAccountsQuery>(async (_, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                await gate.Task;
            }

            return new List<MailAccount> { scenario.Account };
        });

        scenario.SyncEvents.Raise(scenario.Account.Id);
        for (var i = 0; i < 5; i++)
        {
            scenario.SyncEvents.Raise(scenario.Account.Id);
        }

        gate.SetResult();
        await Task.WhenAll(scenario.UiThread.Invocations);

        scenario.UiThread.Invocations.Should().HaveCount(1);
        (scenario.Dispatcher.Sent<GetAccountsQuery>().Count - before).Should().Be(2);
    }

    /// <summary>
    /// After dispose a sync notification no longer refreshes and the subscription is gone.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task AccountSynced_AfterDispose_DoesNothing()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var before = scenario.Dispatcher.Sent<GetAccountsQuery>().Count;

        scenario.ViewModel.Dispose();
        scenario.SyncEvents.Raise(scenario.Account.Id);

        scenario.SyncEvents.HasSubscribers.Should().BeFalse();
        scenario.UiThread.Invocations.Should().BeEmpty();
        scenario.Dispatcher.Sent<GetAccountsQuery>().Count.Should().Be(before);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task EditAccount_Saved_UpdatesTheNodeAndSyncsOnlyForConnectionChanges(bool connectionChanged, int syncs)
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var node = scenario.ViewModel.Accounts[0];
        var changed = new List<string?>();
        node.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        scenario.Dialogs.EditAccountResult = new UpdateAccountResult(connectionChanged);
        scenario.Dialogs.OnEditAccount = () => scenario.Account.ChangeDisplayName("Work");
        var before = scenario.Dispatcher.Sent<SyncAccountCommand>().Count;

        await scenario.ViewModel.EditAccountCommand.ExecuteAsync(node);

        scenario.Dialogs.EditedAccounts.Should().ContainSingle().Which.Id.Should().Be(scenario.Account.Id);
        scenario.ViewModel.Accounts.Should().ContainSingle().Which.Should().BeSameAs(node);
        node.DisplayName.Should().Be("Work");
        node.Initial.Should().Be("W");
        changed.Should().Contain(["Account", "DisplayName", "Initial"]);
        (scenario.Dispatcher.Sent<SyncAccountCommand>().Count - before).Should().Be(syncs);
        if (!connectionChanged)
        {
            scenario.ViewModel.StatusText.Should().Contain("已保存").And.Contain(scenario.Account.EmailAddress);
        }
    }

    [Fact]
    public async Task EditAccount_Cancelled_DoesNotSyncOrReportSaving()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var before = scenario.Dispatcher.Sent<SyncAccountCommand>().Count;

        await scenario.ViewModel.EditAccountCommand.ExecuteAsync(scenario.ViewModel.Accounts[0]);

        scenario.Dispatcher.Sent<SyncAccountCommand>().Count.Should().Be(before);
        scenario.ViewModel.StatusText.Should().NotContain("已保存");
    }

    /// <summary>
    /// Verifies the add-account dialog opens when no account exists.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_NoAccounts_ShowsAddAccountDialog()
    {
        var scenario = new Scenario(hasAccount: false);

        await scenario.StartAsync();

        scenario.Dialogs.AddAccountCalls.Should().Be(1);
        scenario.ViewModel.Accounts.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies nothing is selected without accounts, and adding the first one opens the unified inbox.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task AddAccount_FirstAccount_SelectsUnifiedInbox()
    {
        var scenario = new Scenario(hasAccount: false);
        await scenario.StartAsync();
        scenario.ViewModel.SelectedNode.Should().BeNull();
        scenario.Dialogs.AddAccountResult = true;
        scenario.Dialogs.OnAddAccount = () => scenario.HasAccount = true;

        await scenario.ViewModel.AddAccountCommand.ExecuteAsync(null);
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.SelectedNode.Should().BeSameAs(scenario.ViewModel.UnifiedInbox);
        scenario.ViewModel.Messages.Select(m => m.Subject).Should().Equal("Hello 2", "Hello 1");
    }

    /// <summary>
    /// Verifies folders are sorted with the Inbox first and the unified inbox is opened with the newest message first.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_WithAccount_SelectsUnifiedInboxAndLoadsMessages()
    {
        var scenario = new Scenario();

        await scenario.StartAsync();

        var viewModel = scenario.ViewModel;
        viewModel.Accounts.Should().ContainSingle();
        viewModel.Accounts[0].Folders.Select(f => f.Name).Should().Equal("收件箱", "已发送");
        viewModel.SelectedNode.Should().BeSameAs(viewModel.UnifiedInbox);
        viewModel.Messages.Select(m => m.Subject).Should().Equal("Hello 2", "Hello 1");
        scenario.Dialogs.AddAccountCalls.Should().Be(0);
    }

    /// <summary>
    /// Verifies opening an unread message marks it read locally and persists the state.
    /// </summary>
    [Fact]
    public async Task SelectedMessage_Unread_MarksReadAndPersists()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];

        scenario.ViewModel.SelectedMessage = item;
        await scenario.ViewModel.WhenIdleAsync();

        item.IsRead.Should().BeTrue();
        scenario.Dispatcher.Sent<SetMessageReadCommand>().Should().ContainSingle()
            .Which.Should().Be(new SetMessageReadCommand(item.Message.AccountId, item.Id, true));
    }

    /// <summary>
    /// Verifies a failed persistence rolls the read state back and reports the problem.
    /// </summary>
    [Fact]
    public async Task SelectedMessage_PersistFails_RollsBackAndReports()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<SetMessageReadCommand>(_ => throw new IOException("disk full"));
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];

        scenario.ViewModel.SelectedMessage = item;
        await scenario.ViewModel.WhenIdleAsync();

        item.IsRead.Should().BeFalse();
        scenario.ViewModel.StatusText.Should().Contain("disk full");
    }

    /// <summary>
    /// Verifies already-read messages do not trigger a write.
    /// </summary>
    [Fact]
    public async Task SelectedMessage_AlreadyRead_SendsNothing()
    {
        var scenario = new Scenario();
        scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", isRead: true);
        await scenario.StartAsync();

        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
        await scenario.ViewModel.WhenIdleAsync();

        scenario.Dispatcher.Sent<SetMessageReadCommand>().Should().BeEmpty();
    }

    /// <summary>
    /// Verifies search is scoped to the selected account and replaces the list.
    /// </summary>
    [Fact]
    public async Task SearchCommand_WithText_SearchesSelectedAccount()
    {
        var scenario = new Scenario();
        await scenario.StartInInboxAsync();
        scenario.ViewModel.SearchText = " Hello 2 ";

        await scenario.ViewModel.SearchCommand.ExecuteAsync(null);

        var query = scenario.Dispatcher.Sent<SearchMessagesQuery>().Should().ContainSingle().Subject;
        query.Criteria.Text.Should().Be("Hello 2");
        query.Criteria.AccountId.Should().Be(scenario.Account.Id);
        query.Criteria.FolderId.Should().BeNull();
        scenario.ViewModel.Messages.Select(m => m.Subject).Should().Equal("Hello 2");
        scenario.ViewModel.StatusText.Should().Contain("1");
    }

    /// <summary>
    /// Verifies a blank search restores the folder listing.
    /// </summary>
    [Fact]
    public async Task SearchCommand_Blank_RestoresFolderMessages()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        scenario.ViewModel.SearchText = "Hello 2";
        await scenario.ViewModel.SearchCommand.ExecuteAsync(null);

        scenario.ViewModel.SearchText = "  ";
        await scenario.ViewModel.SearchCommand.ExecuteAsync(null);

        scenario.ViewModel.Messages.Should().HaveCount(2);
    }

    /// <summary>
    /// Verifies the delayed search runs for new text, skips one already shown and restores the folder when cleared.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SearchIfChanged_TextChanges_SearchesOnlyWhenDifferent()
    {
        var scenario = new Scenario();
        await scenario.StartInInboxAsync();

        scenario.ViewModel.SearchText = "Hello 2";
        await scenario.ViewModel.SearchIfChangedAsync();
        await scenario.ViewModel.SearchIfChangedAsync();

        scenario.Dispatcher.Sent<SearchMessagesQuery>().Should().ContainSingle();
        scenario.ViewModel.Messages.Select(m => m.Subject).Should().Equal("Hello 2");

        scenario.ViewModel.SearchText = string.Empty;
        await scenario.ViewModel.SearchIfChangedAsync();

        scenario.ViewModel.Messages.Should().HaveCount(2);
    }

    /// <summary>
    /// Verifies the delayed search does nothing when no search is shown and the text is empty.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SearchIfChanged_NothingEntered_DoesNotSearch()
    {
        var scenario = new Scenario();
        await scenario.StartInInboxAsync();

        await scenario.ViewModel.SearchIfChangedAsync();

        scenario.Dispatcher.Sent<SearchMessagesQuery>().Should().BeEmpty();
    }

    /// <summary>
    /// Verifies the entered conditions are searched without any search text, with whole local days.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SearchCommand_FiltersWithoutText_SearchesWithConditions()
    {
        var scenario = new Scenario();
        await scenario.StartInInboxAsync();
        var filter = scenario.ViewModel.Filter;
        filter.Participants = " alice, bob@example.com ";
        filter.Subject = "Hello";
        filter.DateFrom = new DateOnly(2026, 3, 1);
        filter.DateTo = new DateOnly(2026, 3, 31);
        filter.HasAttachments = true;
        filter.UnreadOnly = true;
        filter.FlaggedOnly = true;

        await scenario.ViewModel.SearchCommand.ExecuteAsync(null);

        scenario.Dispatcher.Sent<SearchMessagesQuery>().Should().ContainSingle().Which.Criteria.Should().Be(new MessageSearchCriteria
        {
            Participants = "alice, bob@example.com",
            Subject = "Hello",
            SentFrom = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero),
            SentBefore = new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero),
            HasAttachments = true,
            UnreadOnly = true,
            FlaggedOnly = true,
            AccountId = scenario.Account.Id,
        });
    }

    /// <summary>
    /// Verifies the chosen scope limits the search to the folder or widens it to every account.
    /// </summary>
    /// <param name="scope">The chosen scope.</param>
    /// <param name="hasAccount">Whether the search names the account.</param>
    /// <param name="hasFolder">Whether the search names the folder.</param>
    /// <returns>A task that completes when the test is done.</returns>
    [Theory]
    [InlineData(SearchScope.CurrentAccount, true, false)]
    [InlineData(SearchScope.CurrentFolder, true, true)]
    [InlineData(SearchScope.AllAccounts, false, false)]
    public async Task SearchCommand_Scope_LimitsAccountAndFolder(SearchScope scope, bool hasAccount, bool hasFolder)
    {
        var scenario = new Scenario();
        await scenario.StartInInboxAsync();
        scenario.ViewModel.SearchText = "Hello";
        scenario.ViewModel.Filter.ScopeIndex = (int)scope;

        await scenario.ViewModel.SearchCommand.ExecuteAsync(null);

        var criteria = scenario.Dispatcher.Sent<SearchMessagesQuery>().Should().ContainSingle().Subject.Criteria;
        criteria.AccountId.Should().Be(hasAccount ? scenario.Account.Id : null);
        criteria.FolderId.Should().Be(hasFolder ? scenario.Inbox.Id : null);
    }

    /// <summary>
    /// Verifies only the scopes that fit the tree selection are offered.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SelectedNode_Changed_OffersMatchingScopes()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var filter = scenario.ViewModel.Filter;

        (filter.CanSearchAccount, filter.CanSearchFolder, filter.ScopeIndex).Should().Be((false, false, (int)SearchScope.AllAccounts));

        scenario.ViewModel.SelectedNode = scenario.ViewModel.Accounts[0];
        (filter.CanSearchAccount, filter.CanSearchFolder, filter.ScopeIndex).Should().Be((true, false, (int)SearchScope.CurrentAccount));

        scenario.ViewModel.SelectedNode = scenario.ViewModel.Accounts[0].Folders[0];
        (filter.CanSearchAccount, filter.CanSearchFolder, filter.ScopeIndex).Should().Be((true, true, (int)SearchScope.CurrentAccount));
        filter.HasActiveFilters.Should().BeFalse();
        await scenario.ViewModel.WhenIdleAsync();
    }

    /// <summary>
    /// Verifies selecting another node removes the conditions but leaves them shown.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SelectedNode_Changed_ResetsFiltersKeepingThemShown()
    {
        var scenario = new Scenario();
        await scenario.StartInInboxAsync();
        var filter = scenario.ViewModel.Filter;
        filter.IsExpanded = true;
        filter.Participants = "alice";
        filter.HasAttachments = true;
        filter.HasActiveFilters.Should().BeTrue();

        scenario.ViewModel.SelectedNode = scenario.ViewModel.TreeRoots[0];
        await scenario.ViewModel.WhenIdleAsync();

        filter.Participants.Should().BeEmpty();
        filter.HasAttachments.Should().BeFalse();
        filter.HasActiveFilters.Should().BeFalse();
        filter.IsExpanded.Should().BeTrue();
    }

    /// <summary>
    /// Verifies a start date after the end date shows the conditions and searches nothing.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SearchCommand_InvalidDateRange_ShowsFiltersWithoutSearching()
    {
        var scenario = new Scenario();
        await scenario.StartInInboxAsync();
        scenario.ViewModel.Filter.DateFrom = new DateOnly(2026, 3, 2);
        scenario.ViewModel.Filter.DateTo = new DateOnly(2026, 3, 1);

        await scenario.ViewModel.SearchCommand.ExecuteAsync(null);

        scenario.ViewModel.Filter.HasInvalidDateRange.Should().BeTrue();
        scenario.ViewModel.Filter.IsExpanded.Should().BeTrue();
        scenario.Dispatcher.Sent<SearchMessagesQuery>().Should().BeEmpty();
    }

    /// <summary>
    /// Verifies a newer search cancels the query of the one still running, which then ends quietly.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SearchCommand_ReplacedWhileRunning_CancelsOldQueryWithoutError()
    {
        var scenario = new Scenario();
        await scenario.StartInInboxAsync();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCancelled = false;
        scenario.Dispatcher.OnAsync<SearchMessagesQuery>(async (query, token) =>
        {
            if (query.Criteria.Text != "slow")
            {
                return new List<MailMessage>();
            }

            firstStarted.SetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException)
            {
                firstCancelled = true;
                throw;
            }

            return new List<MailMessage>();
        });
        scenario.ViewModel.SearchText = "slow";
        var first = scenario.ViewModel.SearchCommand.ExecuteAsync(null);
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        scenario.ViewModel.SearchText = "fast";
        await scenario.ViewModel.SearchCommand.ExecuteAsync(null);
        await first.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        firstCancelled.Should().BeTrue();
        scenario.ViewModel.StatusText.Should().NotContain("Error");
        scenario.ViewModel.Messages.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies text cleared while a search still runs cancels that search and restores the folder.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SearchIfChanged_ClearedWhileSearchRuns_CancelsAndRestoresFolder()
    {
        var scenario = new Scenario();
        await scenario.StartInInboxAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Dispatcher.OnAsync<SearchMessagesQuery>(async (_, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return new List<MailMessage>();
        });
        scenario.ViewModel.SearchText = "slow";
        var running = scenario.ViewModel.SearchIfChangedAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        scenario.ViewModel.SearchText = string.Empty;
        await scenario.ViewModel.SearchIfChangedAsync();
        await running.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        scenario.ViewModel.Messages.Should().HaveCount(2);
    }

    /// <summary>
    /// Verifies text changed back to the shown search while another one runs searches the typed text again.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SearchIfChanged_RevertedWhileOtherSearchRuns_ShowsTypedText()
    {
        var scenario = new Scenario();
        await scenario.StartInInboxAsync();
        scenario.ViewModel.SearchText = "Hello 2";
        await scenario.ViewModel.SearchIfChangedAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Dispatcher.OnAsync<SearchMessagesQuery>(async (query, token) =>
        {
            if (query.Criteria.Text == "Hello 22")
            {
                started.SetResult();
                await Task.Delay(Timeout.Infinite, token);
            }

            return new List<MailMessage>();
        });
        scenario.ViewModel.SearchText = "Hello 22";
        var running = scenario.ViewModel.SearchIfChangedAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        scenario.ViewModel.SearchText = "Hello 2";
        await scenario.ViewModel.SearchIfChangedAsync();
        await running.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        scenario.Dispatcher.Sent<SearchMessagesQuery>().Select(q => q.Criteria.Text)
            .Should().Equal("Hello 2", "Hello 22", "Hello 2");
    }

    /// <summary>
    /// Verifies a search made outdated by a deletion while it runs is searched again, instead of the list staying on the
    /// previous result and every later reload being skipped.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SearchIfChanged_DeletionMakesRunningSearchOutdated_SearchesAgain()
    {
        var scenario = new Scenario();
        scenario.Dialogs.ConfirmResult = true;
        scenario.Dispatcher.On<DeleteMessagesCommand>(c => c.Messages.Count);
        await scenario.StartInInboxAsync();
        scenario.ViewModel.SearchText = "Hello 2";
        await scenario.ViewModel.SearchIfChangedAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = true;
        scenario.Dispatcher.OnAsync<SearchMessagesQuery>(async (query, _) =>
        {
            if (slow && query.Criteria.Text == "Hello")
            {
                started.TrySetResult();
                await release.Task;
            }

            return new List<MailMessage> { TestData.Message(scenario.Account, scenario.Inbox, 9, "Hello new") };
        });
        scenario.ViewModel.SearchText = "Hello";
        var running = scenario.ViewModel.SearchIfChangedAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        scenario.ViewModel.SelectedMessages.Add(scenario.ViewModel.Messages[0]);

        await scenario.ViewModel.DeleteSelectedCommand.ExecuteAsync(null);
        slow = false;
        release.SetResult();
        await running.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await scenario.ViewModel.SearchIfChangedAsync();

        scenario.ViewModel.Messages.Select(m => m.Subject).Should().Equal("Hello new");
    }

    /// <summary>
    /// Verifies the search command can run again while a search is still running, so Enter is not ignored.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SearchCommand_WhileRunning_CanExecuteAgain()
    {
        var scenario = new Scenario();
        await scenario.StartInInboxAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Dispatcher.OnAsync<SearchMessagesQuery>(async (_, token) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            return new List<MailMessage>();
        });
        scenario.ViewModel.SearchText = "slow";
        var running = scenario.ViewModel.SearchCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        scenario.ViewModel.SearchCommand.CanExecute(null).Should().BeTrue();

        scenario.ViewModel.SearchText = string.Empty;
        await scenario.ViewModel.SearchCommand.ExecuteAsync(null);
        await running.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the delayed search leaves a hidden conditions panel alone when the date range is invalid.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SearchIfChanged_InvalidDateRange_DoesNotReopenFilters()
    {
        var scenario = new Scenario();
        await scenario.StartInInboxAsync();
        scenario.ViewModel.Filter.DateFrom = new DateOnly(2026, 3, 2);
        scenario.ViewModel.Filter.DateTo = new DateOnly(2026, 3, 1);
        scenario.ViewModel.Filter.IsExpanded = false;
        scenario.ViewModel.SearchText = "Hello";

        await scenario.ViewModel.SearchIfChangedAsync();

        scenario.ViewModel.Filter.IsExpanded.Should().BeFalse();
        scenario.Dispatcher.Sent<SearchMessagesQuery>().Should().BeEmpty();
    }

    /// <summary>
    /// Verifies clearing the conditions searches again with the text alone, and restores the folder without text.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ClearSearchFiltersCommand_WithAndWithoutText_SearchesOrRestoresFolder()
    {
        var scenario = new Scenario();
        await scenario.StartInInboxAsync();
        scenario.ViewModel.SearchText = "Hello 2";
        scenario.ViewModel.Filter.UnreadOnly = true;
        await scenario.ViewModel.SearchCommand.ExecuteAsync(null);

        await scenario.ViewModel.ClearSearchFiltersCommand.ExecuteAsync(null);

        scenario.Dispatcher.Sent<SearchMessagesQuery>().Last().Criteria.UnreadOnly.Should().BeFalse();
        scenario.ViewModel.Messages.Should().ContainSingle();

        scenario.ViewModel.SearchText = string.Empty;
        await scenario.ViewModel.ClearSearchFiltersCommand.ExecuteAsync(null);

        scenario.Dispatcher.Sent<SearchMessagesQuery>().Should().HaveCount(2);
        scenario.ViewModel.Messages.Should().HaveCount(2);
    }

    /// <summary>
    /// Verifies a search by conditions alone is neither replaced by a refresh nor lost when loading the next page.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task RefreshAndLoadMore_FilterOnlySearch_KeepsSearch()
    {
        var scenario = PagedScenario(120);
        await scenario.StartInInboxAsync();
        scenario.ViewModel.Filter.UnreadOnly = true;
        await scenario.ViewModel.SearchCommand.ExecuteAsync(null);
        var folderQueries = scenario.Dispatcher.Sent<GetMessagesQuery>().Count;

        await scenario.ViewModel.RefreshAsync();
        await scenario.ViewModel.LoadMoreAsync();

        scenario.Dispatcher.Sent<GetMessagesQuery>().Should().HaveCount(folderQueries);
        var last = scenario.Dispatcher.Sent<SearchMessagesQuery>().Last();
        last.Criteria.UnreadOnly.Should().BeTrue();
        last.Skip.Should().Be(50);
        scenario.ViewModel.Messages.Should().HaveCount(100);
    }

    /// <summary>
    /// Verifies the next page of an unread search skips only the listed messages that are still unread.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task LoadMoreAsync_UnreadSearchAfterReading_SkipsOnlyStillUnread()
    {
        var scenario = PagedScenario(120);
        await scenario.StartInInboxAsync();
        scenario.ViewModel.Filter.UnreadOnly = true;
        await scenario.ViewModel.SearchCommand.ExecuteAsync(null);
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
        await scenario.ViewModel.WhenIdleAsync();

        await scenario.ViewModel.LoadMoreAsync();

        scenario.Dispatcher.Sent<SearchMessagesQuery>().Last().Skip.Should().Be(49);
    }

    /// <summary>
    /// Verifies the sync command syncs the selected account and reports the result.
    /// </summary>
    [Fact]
    public async Task SyncCommand_Succeeds_SyncsSelectedAccountAndReports()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();

        await scenario.ViewModel.SyncCommand.ExecuteAsync(null);

        scenario.Dispatcher.Sent<SyncAccountCommand>().Should().ContainSingle().Which.AccountId.Should().Be(scenario.Account.Id);
        scenario.ViewModel.StatusText.Should().Contain("1 封新邮件");
        scenario.ViewModel.IsBusy.Should().BeFalse();
    }

    /// <summary>
    /// Verifies the toolbar sync covers every account although one account is selected.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SyncCommand_AccountSelected_SyncsEveryAccount()
    {
        // Arrange
        var scenario = new Scenario();
        var second = TestData.Account("second@example.com");
        scenario.Dispatcher.On<GetAccountsQuery>(_ => new List<MailAccount> { scenario.Account, second });
        await scenario.StartAsync();
        scenario.ViewModel.SelectedNode = scenario.ViewModel.Accounts.First(a => a.Account.Id == scenario.Account.Id);

        // Act
        await scenario.ViewModel.SyncCommand.ExecuteAsync(null);

        // Assert
        scenario.Dispatcher.Sent<SyncAccountCommand>().Select(c => c.AccountId)
            .Should().BeEquivalentTo([scenario.Account.Id, second.Id]);
    }

    /// <summary>
    /// Verifies the account sync command synchronizes only the given account.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SyncAccountCommand_GivenNode_SyncsOnlyThatAccount()
    {
        // Arrange
        var scenario = new Scenario();
        var second = TestData.Account("second@example.com");
        scenario.Dispatcher.On<GetAccountsQuery>(_ => new List<MailAccount> { scenario.Account, second });
        await scenario.StartAsync();
        var node = scenario.ViewModel.Accounts.First(a => a.Account.Id == second.Id);

        // Act
        await scenario.ViewModel.SyncAccountCommand.ExecuteAsync(node);

        // Assert
        scenario.Dispatcher.Sent<SyncAccountCommand>().Should().ContainSingle().Which.AccountId.Should().Be(second.Id);
    }

    /// <summary>
    /// Verifies a failing account is reported without throwing and busy state is cleared.
    /// </summary>
    [Fact]
    public async Task SyncCommand_Fails_ReportsErrorWithoutThrowing()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<SyncAccountCommand>(_ => throw new IOException("offline"));
        await scenario.StartAsync();

        await scenario.ViewModel.SyncCommand.ExecuteAsync(null);

        scenario.ViewModel.StatusText.Should().Contain("offline");
        scenario.ViewModel.IsBusy.Should().BeFalse();
    }

    /// <summary>
    /// Verifies a manual sync runs the accounts side by side, names those still running and keeps one failure apart from the others.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SyncCommand_SeveralAccounts_SyncsThemInParallel()
    {
        // Arrange
        var scenario = new Scenario();
        var second = TestData.Account("second@example.com");
        scenario.Dispatcher.On<GetAccountsQuery>(_ => new List<MailAccount> { scenario.Account, second });
        var first = new TaskCompletionSource<object?>();
        var other = new TaskCompletionSource<object?>();
        scenario.Dispatcher.OnAsync<SyncAccountCommand>((c, _) => c.AccountId == scenario.Account.Id ? first.Task : other.Task);
        await scenario.StartAsync();
        scenario.ViewModel.SelectedNode = null;

        // Act
        var sync = scenario.ViewModel.SyncCommand.ExecuteAsync(null);
        var startedTogether = scenario.Dispatcher.Sent<SyncAccountCommand>().Count;
        other.SetResult(new SyncResult(1, 3, []));
        await WaitForAsync(() => !scenario.ViewModel.StatusText.Contains(second.EmailAddress, StringComparison.Ordinal));
        var statusWhileFirstRuns = scenario.ViewModel.StatusText;
        first.SetException(new IOException("offline"));
        await sync;

        // Assert
        startedTogether.Should().Be(2);
        statusWhileFirstRuns.Should().Contain(scenario.Account.EmailAddress);
        scenario.ViewModel.StatusText.Should().Contain("3 封新邮件").And.Contain("offline");
        scenario.ViewModel.IsBusy.Should().BeFalse();
    }

    /// <summary>
    /// Verifies another account can be added while the first sync of the previous one is still running.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task AddAccountCommand_FirstSyncRunning_CanAddAnotherAccount()
    {
        // Arrange
        var scenario = new Scenario();
        var accounts = new List<MailAccount> { scenario.Account };
        scenario.Dispatcher.On<GetAccountsQuery>(_ => accounts.ToList());
        var sync = new TaskCompletionSource<object?>();
        scenario.Dispatcher.OnAsync<SyncAccountCommand>((_, _) => sync.Task);
        await scenario.StartAsync();
        scenario.Dialogs.AddAccountResult = true;
        scenario.Dialogs.OnAddAccount = () => accounts.Add(TestData.Account($"added{accounts.Count}@example.com"));

        // Act
        var first = scenario.ViewModel.AddAccountCommand.ExecuteAsync(null);
        var canAddAgain = scenario.ViewModel.AddAccountCommand.CanExecute(null);
        var second = scenario.ViewModel.AddAccountCommand.ExecuteAsync(null);
        sync.SetResult(new SyncResult(1, 0, []));
        await Task.WhenAll(first, second);

        // Assert
        canAddAgain.Should().BeTrue();
        scenario.Dialogs.AddAccountCalls.Should().Be(2);
        scenario.Dispatcher.Sent<SyncAccountCommand>().Select(c => c.AccountId)
            .Should().Equal(accounts[1].Id, accounts[2].Id);
    }

    /// <summary>
    /// Verifies the progress bar stays until the last of several overlapping first syncs has finished.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task AddAccountCommand_OverlappingSyncs_StaysBusyUntilAllFinished()
    {
        // Arrange
        var scenario = new Scenario();
        var accounts = new List<MailAccount> { scenario.Account };
        scenario.Dispatcher.On<GetAccountsQuery>(_ => accounts.ToList());
        var firstSync = new TaskCompletionSource<object?>();
        var secondSync = new TaskCompletionSource<object?>();
        scenario.Dispatcher.OnAsync<SyncAccountCommand>((c, _) => c.AccountId == accounts[1].Id ? firstSync.Task : secondSync.Task);
        await scenario.StartAsync();
        scenario.Dialogs.AddAccountResult = true;
        scenario.Dialogs.OnAddAccount = () => accounts.Add(TestData.Account($"added{accounts.Count}@example.com"));
        var first = scenario.ViewModel.AddAccountCommand.ExecuteAsync(null);
        var second = scenario.ViewModel.AddAccountCommand.ExecuteAsync(null);

        // Act
        firstSync.SetResult(new SyncResult(1, 0, []));
        await first;
        var busyWhileSecondRuns = scenario.ViewModel.IsBusy;
        secondSync.SetResult(new SyncResult(1, 0, []));
        await second;

        // Assert
        busyWhileSecondRuns.Should().BeTrue();
        scenario.ViewModel.IsBusy.Should().BeFalse();
    }

    /// <summary>
    /// Waits until a condition that another thread makes true holds.
    /// </summary>
    /// <param name="condition">The condition.</param>
    /// <returns>A task that completes when the condition holds.</returns>
    private static async Task WaitForAsync(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(5), timeout.Token);
        }
    }

    /// <summary>
    /// Verifies folder-level sync failures are surfaced.
    /// </summary>
    [Fact]
    public async Task SyncCommand_FolderFailures_AreReported()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<SyncAccountCommand>(_ => new SyncResult(1, 0, ["Broken"]));
        await scenario.StartAsync();

        await scenario.ViewModel.SyncCommand.ExecuteAsync(null);

        scenario.ViewModel.StatusText.Should().Contain("1 个文件夹同步失败");
    }

    /// <summary>
    /// Verifies a newly added account is loaded and synchronized.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_AccountAddedInDialog_ReloadsAndSyncsIt()
    {
        var scenario = new Scenario(hasAccount: false);
        scenario.Dialogs.AddAccountResult = true;
        scenario.Dialogs.OnAddAccount = () => scenario.HasAccount = true;

        await scenario.StartAsync();

        scenario.ViewModel.Accounts.Should().ContainSingle();
        scenario.Dispatcher.Sent<SyncAccountCommand>().Should().ContainSingle().Which.AccountId.Should().Be(scenario.Account.Id);
    }

    /// <summary>
    /// Verifies reply opens a compose request addressed to the sender with a quoted body.
    /// </summary>
    [Fact]
    public async Task ReplyCommand_SelectedMessage_OpensReplyCompose()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        scenario.ViewModel.ReplyCommand.CanExecute(null).Should().BeFalse();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];

        await scenario.ViewModel.ReplyCommand.ExecuteAsync(null);

        var request = scenario.Dialogs.ComposeRequests.Should().ContainSingle().Subject;
        request.Mode.Should().Be(ComposeMode.Reply);
        request.To.Should().Be("alice@example.com");
        request.Subject.Should().Be("Re: Hello 2");
        request.InReplyTo.Should().Be("<2@example.com>");
        request.Body.Should().Contain("> line one");
    }

    /// <summary>
    /// Verifies the recipient chosen in the contacts window is written to, and nothing opens when none is chosen.
    /// </summary>
    /// <param name="recipient">The recipient the window returns.</param>
    [Theory]
    [InlineData("Ann <ann@x.com>")]
    [InlineData(null)]
    public async Task OpenContactsCommand_Closed_ComposesToChosenRecipient(string? recipient)
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        scenario.Dialogs.ContactsResult = recipient is null ? null : new ContactsResult(recipient);

        await scenario.ViewModel.OpenContactsCommand.ExecuteAsync(null);

        scenario.Dialogs.ContactsRequests.Should().ContainSingle().Which.Should().BeNull();
        scenario.Dialogs.ComposeRequests.Select(r => r.To).Should().Equal(recipient is null ? [] : [recipient]);
    }

    /// <summary>
    /// Creates a scenario whose newest message goes to the own account and two others.
    /// </summary>
    /// <returns>The started scenario with that message selected.</returns>
    private static async Task<Scenario> StartWithRecipientsAsync()
    {
        var scenario = new Scenario();
        scenario.Messages[1] = MailMessage.Create(
            scenario.Account.Id,
            scenario.Inbox.Id,
            2,
            "To several",
            "Alice",
            "alice@example.com",
            "me@example.com, bob@example.com, unknown@invalid, ALICE@example.com",
            new DateTimeOffset(2026, 1, 1, 1, 0, 0, TimeSpan.Zero),
            "text",
            null,
            "<2@example.com>",
            true);
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
        return scenario;
    }

    /// <summary>
    /// Verifies listed messages announce their sender again when the name order changes.
    /// </summary>
    [Fact]
    public async Task ContactNameOrder_Changed_RefreshesListedNames()
    {
        var scenario = await StartWithRecipientsAsync();
        var changed = new List<string?>();
        scenario.ViewModel.Messages[0].PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        scenario.Settings.SetContactNameOrder("familyFirst");

        changed.Should().Contain("FromDisplay");
        changed.Clear();
        scenario.ViewModel.Dispose();
        scenario.Settings.SetContactNameOrder("auto");
        changed.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies the "add to contacts" menu lists the sender and the recipients once, without the own account and unusable
    /// addresses, and marks those already saved.
    /// </summary>
    [Fact]
    public async Task RefreshContactTargets_SelectedMessage_ListsSenderAndRecipients()
    {
        var scenario = await StartWithRecipientsAsync();
        scenario.ContactNames["bob@example.com"] = "Bob Brown";
        await scenario.ViewModel.OpenContactsCommand.ExecuteAsync(null);

        scenario.ViewModel.RefreshContactTargets();

        scenario.ViewModel.CanAddContact.Should().BeTrue();
        scenario.ViewModel.ContactTargets.Select(t => t.Header).Should().Equal(
            "发件人：Alice <alice@example.com>",
            "收件人：Bob Brown <bob@example.com>（已添加）");
    }

    /// <summary>
    /// Verifies choosing an entry opens the contacts window for that address.
    /// </summary>
    [Fact]
    public async Task ContactTarget_Recipient_OpensContactsForAddress()
    {
        var scenario = await StartWithRecipientsAsync();
        scenario.ViewModel.RefreshContactTargets();

        scenario.ViewModel.ContactTargets[1].Command.Execute(null);

        scenario.Dialogs.ContactsRequests.Should().ContainSingle()
            .Which.Should().Be(new ContactsRequest(string.Empty, "bob@example.com"));
    }

    /// <summary>
    /// Verifies showing the messages of an address leaves the account page and searches every account for all addresses of the contact.
    /// </summary>
    [Fact]
    public async Task HeaderAddress_Correspondence_SearchesAllAccountsForTheContact()
    {
        var scenario = await StartWithRecipientsAsync();
        scenario.Dispatcher.On<GetCorrespondentAddressesQuery>(
            q => (IReadOnlyList<string>)new List<string> { q.Address, "bob@work.example.com" });
        var bob = scenario.ViewModel.SelectedMessage!.RecipientAddresses[1];
        scenario.ViewModel.SelectedNode = scenario.ViewModel.Accounts[0];
        await scenario.ViewModel.WhenIdleAsync();
        var activations = 0;
        scenario.ViewModel.ActivationRequested += (_, _) => activations++;

        await bob.CorrespondenceCommand.ExecuteAsync(null);

        scenario.ViewModel.SelectedNode.Should().BeSameAs(scenario.ViewModel.UnifiedInbox);
        scenario.ViewModel.IsAccountPageShown.Should().BeFalse();
        scenario.ViewModel.Filter.IsExpanded.Should().BeTrue();
        scenario.ViewModel.Filter.Participants.Should().Be("bob@example.com, bob@work.example.com");
        scenario.Dispatcher.Sent<SearchMessagesQuery>().Should().ContainSingle().Which.Criteria.Should()
            .Be(new MessageSearchCriteria { Participants = "bob@example.com, bob@work.example.com" });
        activations.Should().Be(1);
    }

    /// <summary>
    /// Verifies a manual synchronization keeps the shown search results.
    /// </summary>
    [Fact]
    public async Task SyncCommand_SearchShown_SearchesAgain()
    {
        var scenario = new Scenario();
        await scenario.StartInInboxAsync();
        scenario.ViewModel.SearchText = "Hello";
        await scenario.ViewModel.SearchCommand.ExecuteAsync(null);
        var listed = scenario.ViewModel.Messages.Select(x => x.Id).ToList();

        await scenario.ViewModel.SyncCommand.ExecuteAsync(null);

        scenario.Dispatcher.Sent<SearchMessagesQuery>().Should().HaveCount(2);
        scenario.ViewModel.Messages.Select(x => x.Id).Should().Equal(listed);
    }

    /// <summary>
    /// Verifies the correspondence menu lists the same people as the contacts menu and searches for the chosen one.
    /// </summary>
    [Fact]
    public async Task CorrespondenceTarget_Recipient_SearchesForAddress()
    {
        var scenario = await StartWithRecipientsAsync();
        scenario.Dispatcher.On<GetCorrespondentAddressesQuery>(q => (IReadOnlyList<string>)new List<string> { q.Address });
        scenario.ViewModel.RefreshContactTargets();
        scenario.ViewModel.CanShowCorrespondence.Should().BeTrue();
        scenario.ViewModel.CorrespondenceTargets.Select(t => t.Header).Should().Equal(
            "发件人：Alice <alice@example.com>",
            "收件人：bob@example.com");

        scenario.ViewModel.CorrespondenceTargets[1].Command.Execute(null);
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.Filter.Participants.Should().Be("bob@example.com");
        scenario.Dispatcher.Sent<SearchMessagesQuery>().Should().ContainSingle();
    }

    /// <summary>
    /// Verifies the contacts window can ask for the messages of a contact.
    /// </summary>
    [Fact]
    public async Task OpenContactsCommand_CorrespondenceChosen_Searches()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        scenario.Dialogs.ContactsResult = new ContactsResult(Correspondents: ["a@x.com", "b@x.com"]);

        await scenario.ViewModel.OpenContactsCommand.ExecuteAsync(null);

        scenario.ViewModel.Filter.Participants.Should().Be("a@x.com, b@x.com");
        scenario.Dispatcher.Sent<SearchMessagesQuery>().Should().ContainSingle();
        scenario.Dialogs.ComposeRequests.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies the menu is empty for a selection of several messages.
    /// </summary>
    [Fact]
    public async Task RefreshContactTargets_SeveralMessages_IsEmpty()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
        scenario.ViewModel.SelectedMessages.Clear();
        foreach (var message in scenario.ViewModel.Messages)
        {
            scenario.ViewModel.SelectedMessages.Add(message);
        }

        scenario.ViewModel.RefreshContactTargets();

        scenario.ViewModel.CanAddContact.Should().BeFalse();
        scenario.ViewModel.CanShowCorrespondence.Should().BeFalse();
    }

    /// <summary>
    /// Verifies the first list already shows contact names, and closing the contacts window updates them.
    /// </summary>
    [Fact]
    public async Task OpenContactsCommand_NameAdded_ListedMessagesShowIt()
    {
        var scenario = new Scenario();
        scenario.ContactNames["alice@example.com"] = "Alice Smith";
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];
        item.FromDisplay.Should().Be("Alice Smith <alice@example.com>");
        var changed = new List<string?>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        scenario.ContactNames["alice@example.com"] = "Ally";

        await scenario.ViewModel.OpenContactsCommand.ExecuteAsync(null);

        item.FromDisplay.Should().Be("Ally <alice@example.com>");
        changed.Should().Contain(nameof(MessageItemViewModel.FromDisplay));
    }

    /// <summary>
    /// Verifies the menu of a header address writes from the account of the message, copies and opens the contact.
    /// </summary>
    [Fact]
    public async Task HeaderAddress_Commands_ActOnTheAddress()
    {
        var scenario = await StartWithRecipientsAsync();
        scenario.ContactNames["bob@example.com"] = "Bob Brown";
        await scenario.ViewModel.OpenContactsCommand.ExecuteAsync(null);
        var bob = scenario.ViewModel.SelectedMessage!.RecipientAddresses[1];
        bob.Text.Should().Be("Bob Brown <bob@example.com>");
        bob.ContactText.Should().Be("查看联系人");

        await bob.WriteCommand.ExecuteAsync(null);
        await bob.CopyCommand.ExecuteAsync(null);
        await bob.ContactCommand.ExecuteAsync(null);

        var compose = scenario.Dialogs.ComposeRequests.Should().ContainSingle().Subject;
        compose.To.Should().Be("Bob Brown <bob@example.com>");
        compose.AccountId.Should().Be(scenario.Account.Id);
        scenario.Dialogs.CopiedTexts.Should().Equal("bob@example.com");
        scenario.Dialogs.ContactsRequests[^1].Should().Be(new ContactsRequest(string.Empty, "bob@example.com"));
    }

    /// <summary>
    /// Verifies a placeholder address can only be copied.
    /// </summary>
    [Fact]
    public async Task HeaderAddress_Placeholder_CannotBeAddedOrWrittenTo()
    {
        var scenario = await StartWithRecipientsAsync();

        var placeholder = scenario.ViewModel.SelectedMessage!.RecipientAddresses[2];

        placeholder.CanBeContact.Should().BeFalse();
        placeholder.ContactCommand.CanExecute(null).Should().BeFalse();
        placeholder.WriteCommand.CanExecute(null).Should().BeFalse();
        placeholder.CopyCommand.CanExecute(null).Should().BeTrue();
    }

    /// <summary>
    /// Verifies a reply to a contact carries nothing from the address book.
    /// </summary>
    [Fact]
    public async Task ReplyCommand_SenderIsContact_UsesBareAddress()
    {
        var scenario = new Scenario();
        scenario.ContactNames["alice@example.com"] = "Private Sender Note";
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];

        await scenario.ViewModel.ReplyCommand.ExecuteAsync(null);

        var request = scenario.Dialogs.ComposeRequests.Should().ContainSingle().Subject;
        request.To.Should().Be("alice@example.com");
        request.Body.Should().Contain("Alice <alice@example.com>").And.NotContain("Private");
    }

    /// <summary>
    /// Verifies a forwarded header carries nothing from the address book.
    /// </summary>
    [Fact]
    public async Task ForwardCommand_Contacts_KeepsTheHeaderOfTheMail()
    {
        var scenario = new Scenario();
        scenario.ContactNames["alice@example.com"] = "Private Sender Note";
        scenario.ContactNames["me@example.com"] = "Private Recipient Note";
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];

        await scenario.ViewModel.ForwardCommand.ExecuteAsync(null);

        scenario.Dialogs.ComposeRequests.Should().ContainSingle().Which.Body
            .Should().Contain("Alice <alice@example.com>").And.Contain("me@example.com").And.NotContain("Private");
    }

    /// <summary>
    /// Verifies forward opens a compose request with a forwarded body and no recipients.
    /// </summary>
    [Fact]
    public async Task ForwardCommand_SelectedMessage_OpensForwardCompose()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];

        await scenario.ViewModel.ForwardCommand.ExecuteAsync(null);

        var request = scenario.Dialogs.ComposeRequests.Should().ContainSingle().Subject;
        request.Mode.Should().Be(ComposeMode.Forward);
        request.To.Should().BeEmpty();
        request.Subject.Should().Be("Fwd: Hello 2");
        request.Body.Should().Contain("转发的邮件").And.Contain("line one");
    }

    /// <summary>
    /// Verifies the compose command defaults to the account of the current selection.
    /// </summary>
    [Fact]
    public async Task ComposeCommand_Executed_OpensNewComposeForSelectedAccount()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();

        await scenario.ViewModel.ComposeCommand.ExecuteAsync(null);

        var request = scenario.Dialogs.ComposeRequests.Should().ContainSingle().Subject;
        request.Mode.Should().Be(ComposeMode.New);
        request.AccountId.Should().Be(scenario.Account.Id);
    }

    /// <summary>
    /// Verifies toggling the flag updates the item and persists it, and rolls back on failure.
    /// </summary>
    [Fact]
    public async Task ToggleFlagCommand_Toggles_AndRollsBackOnFailure()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];
        scenario.ViewModel.SelectedMessage = item;
        await scenario.ViewModel.WhenIdleAsync();

        await scenario.ViewModel.ToggleFlagCommand.ExecuteAsync(null);
        item.IsFlagged.Should().BeTrue();
        scenario.Dispatcher.Sent<SetMessageFlaggedCommand>().Single().IsFlagged.Should().BeTrue();

        scenario.Dispatcher.On<SetMessageFlaggedCommand>(_ => throw new IOException("locked"));
        await scenario.ViewModel.ToggleFlagCommand.ExecuteAsync(null);
        item.IsFlagged.Should().BeTrue();
        scenario.ViewModel.StatusText.Should().Contain("locked");
    }

    /// <summary>
    /// Verifies the browser command is only available for messages with an HTML body and passes it on.
    /// </summary>
    [Fact]
    public async Task OpenHtmlCommand_MessageWithHtml_ShowsHtmlInBrowser()
    {
        var scenario = new Scenario();
        scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<p>rich</p>");
        await scenario.StartAsync();

        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
        await scenario.ViewModel.WhenIdleAsync();
        scenario.ViewModel.OpenHtmlCommand.CanExecute(null).Should().BeTrue();
        scenario.ViewModel.OpenHtmlCommand.Execute(null);

        scenario.Dialogs.BrowserHtml.Should().Equal("<p>rich</p>");

        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[1];
        scenario.ViewModel.OpenHtmlCommand.CanExecute(null).Should().BeFalse();
    }

    /// <summary>
    /// Verifies the reading pane gets an HTML document only for messages that have an HTML body.
    /// </summary>
    [Fact]
    public async Task HtmlDocument_MessageWithAndWithoutHtml_IsBuiltOnlyWhenPresent()
    {
        var scenario = new Scenario();
        scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<p>rich</p>");
        await scenario.StartAsync();

        scenario.ViewModel.Messages[0].HtmlDocument.Should().Contain("<p>rich</p>").And.Contain("Content-Security-Policy");
        scenario.ViewModel.Messages[1].HtmlDocument.Should().BeNull();
    }

    /// <summary>
    /// Verifies selecting a message with embedded images downloads them once and shows them as data URIs.
    /// </summary>
    [Fact]
    public async Task SelectedMessage_HtmlWithCid_LoadsInlineImagesOnce()
    {
        var scenario = new Scenario();
        scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<img src=\"cid:Logo\">");
        scenario.Dispatcher.On<GetInlineImagesQuery>(_ => new Dictionary<string, InlineImage> { ["logo"] = new("image/png", new byte[] { 1, 2, 3 }) });
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];

        scenario.ViewModel.SelectedMessage = item;
        await scenario.ViewModel.WhenIdleAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[1];
        scenario.ViewModel.SelectedMessage = item;
        await scenario.ViewModel.WhenIdleAsync();

        var queries = scenario.Dispatcher.Sent<GetInlineImagesQuery>();
        queries.Should().ContainSingle().Which.Should().Be(new GetInlineImagesQuery(scenario.Account.Id, item.Id));
        item.InlineImages.Should().ContainKey("logo");
        item.HtmlDocument.Should().Contain("data:image/png;base64,AQID").And.NotContain("cid:Logo");
    }

    /// <summary>
    /// Verifies messages without embedded-image references never contact the server for images.
    /// </summary>
    [Fact]
    public async Task SelectedMessage_NoCidReferences_SendsNoInlineImageQuery()
    {
        var scenario = new Scenario();
        scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<p>plain html</p>");
        await scenario.StartAsync();

        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[1];
        await scenario.ViewModel.WhenIdleAsync();

        scenario.Dispatcher.Sent<GetInlineImagesQuery>().Should().BeEmpty();
    }

    /// <summary>
    /// Verifies a failed image download is reported in the status bar, keeps the message readable and is retried on the next selection.
    /// </summary>
    [Fact]
    public async Task SelectedMessage_InlineImageQueryFails_ReportsErrorAndRetriesLater()
    {
        var scenario = new Scenario();
        scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<img src=\"cid:logo\">");
        var attempts = 0;
        scenario.Dispatcher.On<GetInlineImagesQuery>(_ =>
        {
            attempts++;
            return attempts == 1
                ? throw new IOException("offline")
                : new Dictionary<string, InlineImage> { ["logo"] = new("image/gif", new byte[] { 7 }) };
        });
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];

        scenario.ViewModel.SelectedMessage = item;
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.StatusText.Should().Contain(scenario.Localizer["Error_InlineImages"]).And.Contain("offline");
        item.InlineImages.Should().BeEmpty();
        item.HtmlDocument.Should().Contain("cid:logo");

        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[1];
        scenario.ViewModel.SelectedMessage = item;
        await scenario.ViewModel.WhenIdleAsync();

        attempts.Should().Be(2);
        item.HtmlDocument.Should().Contain("data:image/gif;base64,Bw==");
    }

    /// <summary>
    /// Makes a message the way the list queries return it: without its HTML body.
    /// </summary>
    /// <param name="message">The complete message.</param>
    /// <returns>The same message as a list shows it.</returns>
    private static MailMessage Listed(MailMessage message)
    {
        return MailMessage.FromListRow(new MessageListRow
        {
            Id = message.Id,
            AccountId = message.AccountId,
            FolderId = message.FolderId,
            Uid = message.Uid,
            Subject = message.Subject,
            FromName = message.FromName,
            FromAddress = message.FromAddress,
            Recipients = message.Recipients,
            SentAt = message.SentAt,
            BodyText = message.BodyText,
            Preview = message.Preview,
            IsRead = message.IsRead,
            IsFlagged = message.IsFlagged,
            IsFlagSyncPending = message.IsFlagSyncPending,
            IsDeletePending = message.IsDeletePending,
            HasHtml = message.HasHtml,
            Attachments = [.. message.Attachments],
        });
    }

    /// <summary>
    /// Verifies a message listed without its HTML shows nothing until it is selected, then reads the body once and shows it.
    /// </summary>
    [Fact]
    public async Task SelectedMessage_ListedWithoutHtml_ReadsTheBodyOnceAndShowsIt()
    {
        var scenario = new Scenario();
        var full = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<p>rich</p>");
        scenario.Messages[1] = Listed(full);
        scenario.Dispatcher.On<GetMessageHtmlQuery>(_ => "<p>rich</p>");
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];
        item.HasHtml.Should().BeTrue();
        item.HtmlDocument.Should().BeNull();

        scenario.ViewModel.SelectedMessage = item;
        await scenario.ViewModel.WhenIdleAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[1];
        scenario.ViewModel.SelectedMessage = item;
        await scenario.ViewModel.WhenIdleAsync();

        scenario.Dispatcher.Sent<GetMessageHtmlQuery>().Should().ContainSingle()
            .Which.Should().Be(new GetMessageHtmlQuery(scenario.Account.Id, item.Id));
        item.HtmlDocument.Should().Contain("<p>rich</p>");
        scenario.ViewModel.OpenHtmlCommand.CanExecute(null).Should().BeTrue();
    }

    /// <summary>
    /// Verifies what depends on the HTML (embedded images) is requested only after the body was read.
    /// </summary>
    [Fact]
    public async Task SelectedMessage_ListedWithoutHtml_LoadsInlineImagesAfterTheBody()
    {
        var scenario = new Scenario();
        var full = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<img src=\"cid:logo\">");
        scenario.Messages[1] = Listed(full);
        scenario.Dispatcher.On<GetMessageHtmlQuery>(_ => "<img src=\"cid:logo\">");
        scenario.Dispatcher.On<GetInlineImagesQuery>(_ => new Dictionary<string, InlineImage> { ["logo"] = new("image/png", new byte[] { 1, 2, 3 }) });
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];

        scenario.ViewModel.SelectedMessage = item;
        await scenario.ViewModel.WhenIdleAsync();

        scenario.Dispatcher.Sent<GetInlineImagesQuery>().Should().ContainSingle();
        item.HtmlDocument.Should().Contain("data:image/png;base64,AQID");
    }

    /// <summary>
    /// Verifies a failed body read is reported and retried when the message is selected again.
    /// </summary>
    [Fact]
    public async Task SelectedMessage_BodyReadFails_ReportsErrorAndRetriesLater()
    {
        var scenario = new Scenario();
        scenario.Messages[1] = Listed(TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<p>rich</p>"));
        var attempts = 0;
        scenario.Dispatcher.On<GetMessageHtmlQuery>(_ =>
        {
            attempts++;
            return attempts == 1 ? throw new IOException("locked") : "<p>rich</p>";
        });
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];

        scenario.ViewModel.SelectedMessage = item;
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.StatusText.Should().Contain(scenario.Localizer["Error_LoadMessages"]).And.Contain("locked");
        item.HtmlDocument.Should().BeNull();

        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[1];
        scenario.ViewModel.SelectedMessage = item;
        await scenario.ViewModel.WhenIdleAsync();

        attempts.Should().Be(2);
        item.HtmlDocument.Should().Contain("<p>rich</p>");
    }

    /// <summary>
    /// Verifies remote images are reported as blocked until the user allows them for the message.
    /// </summary>
    [Fact]
    public async Task LoadRemoteImagesCommand_BlockedRemoteImages_AllowsThemForThatMessageOnly()
    {
        var scenario = new Scenario();
        scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<img src=\"https://x.example/a.png\">");
        await scenario.StartAsync();
        var remote = scenario.ViewModel.Messages[0];
        var plain = scenario.ViewModel.Messages[1];

        remote.HasBlockedRemoteImages.Should().BeTrue();
        remote.HtmlDocument.Should().NotContain("img-src data: https: http:");
        plain.HasBlockedRemoteImages.Should().BeFalse();

        var raised = new List<string?>();
        remote.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        remote.LoadRemoteImagesCommand.Execute(null);

        remote.AllowRemoteImages.Should().BeTrue();
        remote.HasBlockedRemoteImages.Should().BeFalse();
        remote.HtmlDocument.Should().Contain("img-src data: https: http:");
        raised.Should().Contain(["HtmlDocument", "HasBlockedRemoteImages"]);
        plain.AllowRemoteImages.Should().BeFalse();
    }

    /// <summary>
    /// Verifies listed messages follow the app theme, and only an HTML message in a dark theme can be switched to its original colors.
    /// </summary>
    /// <param name="dark">Whether the app theme is dark.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HtmlDocument_AppTheme_DecidesTheColorsOfTheBody(bool dark)
    {
        var scenario = new Scenario();
        scenario.ColorMode.IsHtmlMailDark = dark;
        scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<p>rich</p>");
        await scenario.StartAsync();
        var html = scenario.ViewModel.Messages[0];
        var text = scenario.ViewModel.Messages[1];

        html.IsDarkBody.Should().Be(dark);
        html.HtmlDocument.Should().Be(Swiftlet.Desktop.Html.HtmlMailDocument.Build("<p>rich</p>", dark: dark));
        html.ToggleColorsCommand.CanExecute(null).Should().Be(dark);
        html.ToggleColorsText.Should().Be(scenario.Localizer[dark ? "Reader_ShowOriginalColors" : "Reader_ShowDarkColors"]);
        text.ToggleColorsCommand.CanExecute(null).Should().BeFalse();
    }

    /// <summary>
    /// Verifies the command switches one message to its original colors and back.
    /// </summary>
    [Fact]
    public async Task ToggleColorsCommand_DarkTheme_SwitchesThatMessageOnly()
    {
        var scenario = new Scenario();
        scenario.ColorMode.IsHtmlMailDark = true;
        scenario.Messages[0] = TestData.Message(scenario.Account, scenario.Inbox, 1, "Hello 1", html: "<p>one</p>");
        scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<p>two</p>");
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];
        var other = scenario.ViewModel.Messages[1];
        item.ToggleColorsText.Should().Be(scenario.Localizer["Reader_ShowOriginalColors"]);
        var raised = new List<string?>();
        item.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        item.ToggleColorsCommand.Execute(null);

        item.IsDarkBody.Should().BeFalse();
        item.HtmlDocument.Should().Be(Swiftlet.Desktop.Html.HtmlMailDocument.Build("<p>two</p>"));
        item.ToggleColorsText.Should().Be(scenario.Localizer["Reader_ShowDarkColors"]);
        raised.Should().Contain(["HtmlDocument", "IsDarkBody", "ToggleColorsText"]);
        other.IsDarkBody.Should().BeTrue();

        item.ToggleColorsCommand.Execute(null);

        item.IsDarkBody.Should().BeTrue();
    }

    /// <summary>
    /// Verifies a theme change reaches listed messages and message windows, and keeps a chosen original view.
    /// </summary>
    [Fact]
    public async Task ColorModeChanged_ListedAndWindowMessages_FollowTheTheme()
    {
        var scenario = new Scenario();
        scenario.Messages[0] = TestData.Message(scenario.Account, scenario.Inbox, 1, "Hello 1", html: "<p>one</p>");
        scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<p>two</p>");
        scenario.Messages[0].SetLabels([scenario.Work]);
        await scenario.StartAsync();
        scenario.ViewModel.OpenMessageWindow(scenario.ViewModel.Messages[0]);
        var windowed = scenario.Dialogs.MessageWindows.Single().Item;
        scenario.ViewModel.SelectedNode = scenario.ViewModel.LabelNodes.Single();
        await scenario.ViewModel.WhenIdleAsync();
        var listed = scenario.ViewModel.Messages.Single();
        listed.Should().NotBeSameAs(windowed);
        var enabledChanges = 0;
        windowed.ToggleColorsCommand.CanExecuteChanged += (_, _) => enabledChanges++;

        scenario.ColorMode.IsHtmlMailDark = true;

        enabledChanges.Should().BePositive();
        windowed.ToggleColorsCommand.CanExecute(null).Should().BeTrue();

        listed.IsDarkBody.Should().BeTrue();
        windowed.IsDarkBody.Should().BeTrue();

        windowed.ToggleColorsCommand.Execute(null);
        scenario.ColorMode.IsHtmlMailDark = false;
        scenario.ColorMode.IsHtmlMailDark = true;

        windowed.IsDarkBody.Should().BeFalse();
        listed.IsDarkBody.Should().BeTrue();
    }

    /// <summary>
    /// Verifies a disposed view model no longer listens to the theme.
    /// </summary>
    [Fact]
    public async Task ColorModeChanged_AfterDispose_DoesNothing()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];
        scenario.ViewModel.Dispose();

        scenario.ColorMode.IsHtmlMailDark = true;

        item.IsDarkTheme.Should().BeFalse();
    }

    /// <summary>
    /// Creates a scenario whose two messages come from the given senders and both load remote images.
    /// </summary>
    /// <param name="newestSender">The sender of the newest message (listed first).</param>
    /// <param name="olderSender">The sender of the older message.</param>
    /// <returns>The started scenario.</returns>
    private static async Task<Scenario> StartRemoteImageScenarioAsync(string newestSender, string olderSender)
    {
        const string Html = "<img src=\"https://x.example/a.png\">";
        var scenario = new Scenario();
        scenario.Messages[0] = TestData.Message(scenario.Account, scenario.Inbox, 1, "Hello 1", html: Html, fromAddress: olderSender);
        scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: Html, fromAddress: newestSender);
        await scenario.StartAsync();
        return scenario;
    }

    /// <summary>
    /// Verifies a message from a sender with a saved address rule shows its images at once, without the banner.
    /// </summary>
    /// <param name="rule">The saved rule.</param>
    [Theory]
    [InlineData("alice@example.com")]
    [InlineData("example.com")]
    public async Task SelectedMessage_SenderMatchesSavedRule_LoadsImagesWithoutBanner(string rule)
    {
        var scenario = await StartRemoteImageScenarioAsync("alice@example.com", "bob@other.org");
        await scenario.RemoteImageRules.AddAsync(rule, TestContext.Current.CancellationToken);

        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
        await scenario.ViewModel.WhenIdleAsync();

        var selected = scenario.ViewModel.SelectedMessage!;
        selected.AllowRemoteImages.Should().BeTrue();
        selected.HasBlockedRemoteImages.Should().BeFalse();
        selected.HtmlDocument.Should().Contain("img-src data: https: http:");
    }

    /// <summary>
    /// Verifies a sender without a rule keeps the images blocked.
    /// </summary>
    [Fact]
    public async Task SelectedMessage_NoMatchingRule_StaysBlocked()
    {
        var scenario = await StartRemoteImageScenarioAsync("alice@example.com", "bob@other.org");
        await scenario.RemoteImageRules.AddAsync("other.org", TestContext.Current.CancellationToken);

        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.SelectedMessage!.HasBlockedRemoteImages.Should().BeTrue();
        scenario.ViewModel.SelectedMessage.AllowRemoteImages.Should().BeFalse();
    }

    /// <summary>
    /// Verifies "always allow this sender" saves the address, allows the message now and auto-allows the sender's other mail.
    /// </summary>
    [Fact]
    public async Task AlwaysAllowSenderCommand_Executed_SavesAddressAndAllowsSenderMessages()
    {
        var scenario = await StartRemoteImageScenarioAsync("alice@example.com", "alice@example.com");
        var first = scenario.ViewModel.Messages[0];

        first.CanRememberSender.Should().BeTrue();
        first.AlwaysAllowSenderText.Should().Be("总是加载 alice@example.com 的图片");
        await first.AlwaysAllowSenderCommand.ExecuteAsync(null);

        scenario.RemoteImageRules.AddCalls.Should().Equal("alice@example.com");
        first.AllowRemoteImages.Should().BeTrue();

        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[1];
        await scenario.ViewModel.WhenIdleAsync();
        scenario.ViewModel.SelectedMessage!.AllowRemoteImages.Should().BeTrue();
    }

    /// <summary>
    /// Verifies "always allow this domain" saves the domain, which then covers other senders of that domain.
    /// </summary>
    [Fact]
    public async Task AlwaysAllowDomainCommand_Executed_SavesDomainAndAllowsOtherSendersThere()
    {
        var scenario = await StartRemoteImageScenarioAsync("alice@example.com", "carol@mail.example.com");
        var first = scenario.ViewModel.Messages[0];

        first.AlwaysAllowDomainText.Should().Be("总是加载 example.com 域发件人的图片");
        await first.AlwaysAllowDomainCommand.ExecuteAsync(null);

        scenario.RemoteImageRules.AddCalls.Should().Equal("example.com");
        first.AllowRemoteImages.Should().BeTrue();

        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[1];
        await scenario.ViewModel.WhenIdleAsync();
        scenario.ViewModel.SelectedMessage!.AllowRemoteImages.Should().BeTrue();
    }

    /// <summary>
    /// Verifies a failed rule save still shows the images of the message and reports the failure.
    /// </summary>
    [Fact]
    public async Task AlwaysAllowSenderCommand_SaveFails_StillAllowsMessageAndReportsError()
    {
        var scenario = await StartRemoteImageScenarioAsync("alice@example.com", "bob@other.org");
        scenario.RemoteImageRules.AddFailure = new IOException("disk full");
        var first = scenario.ViewModel.Messages[0];

        await first.AlwaysAllowSenderCommand.ExecuteAsync(null);

        first.AllowRemoteImages.Should().BeTrue();
        scenario.ViewModel.StatusText.Should().Contain("保存图片规则失败").And.Contain("disk full");
        scenario.RemoteImageRules.Rules.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies a sender address that cannot be turned into a rule offers no "always allow" choice.
    /// </summary>
    [Fact]
    public async Task CanRememberSender_UnknownSender_IsFalseAndSavesNothing()
    {
        var scenario = await StartRemoteImageScenarioAsync("unknown@invalid", "bob@other.org");
        var first = scenario.ViewModel.Messages[0];

        first.CanRememberSender.Should().BeFalse();
        first.SenderRule.Should().BeNull();
        first.DomainRule.Should().BeNull();
        await first.AlwaysAllowSenderCommand.ExecuteAsync(null);

        scenario.RemoteImageRules.AddCalls.Should().BeEmpty();
        first.AllowRemoteImages.Should().BeTrue();
    }

    /// <summary>
    /// Verifies an attachment is downloaded on demand and written to the chosen path.
    /// </summary>
    [Fact]
    public async Task AttachmentSaveCommand_PathChosen_DownloadsAndWritesFile()
    {
        var ct = TestContext.Current.CancellationToken;
        var scenario = new Scenario();
        scenario.Messages[1].AddAttachment("report.bin", "application/octet-stream", 3);
        var target = Path.Combine(Path.GetTempPath(), $"swiftlet-{Guid.NewGuid():N}.bin");
        scenario.Dialogs.SavePath = target;
        scenario.Dispatcher.On<DownloadAttachmentQuery>(_ => new DownloadedAttachment("report.bin", "application/octet-stream", new byte[] { 7, 8, 9 }));
        await scenario.StartAsync();
        var attachment = scenario.ViewModel.Messages[0].Attachments.Should().ContainSingle().Subject;

        try
        {
            await attachment.SaveCommand.ExecuteAsync(null);

            (await File.ReadAllBytesAsync(target, ct)).Should().Equal(7, 8, 9);
            scenario.ViewModel.StatusText.Should().Contain(target);
        }
        finally
        {
            File.Delete(target);
        }
    }

    /// <summary>
    /// Verifies cancelling the save picker downloads nothing.
    /// </summary>
    [Fact]
    public async Task AttachmentSaveCommand_PickerCancelled_DownloadsNothing()
    {
        var scenario = new Scenario();
        scenario.Messages[1].AddAttachment("report.bin", "application/octet-stream", 3);
        scenario.Dialogs.SavePath = null;
        await scenario.StartAsync();

        await scenario.ViewModel.Messages[0].Attachments[0].SaveCommand.ExecuteAsync(null);

        scenario.Dispatcher.Sent<DownloadAttachmentQuery>().Should().BeEmpty();
    }

    /// <summary>
    /// Verifies a failing download is reported instead of crashing.
    /// </summary>
    [Fact]
    public async Task AttachmentSaveCommand_DownloadFails_ReportsError()
    {
        var scenario = new Scenario();
        scenario.Messages[1].AddAttachment("report.bin", "application/octet-stream", 3);
        scenario.Dialogs.SavePath = Path.Combine(Path.GetTempPath(), $"swiftlet-{Guid.NewGuid():N}.bin");
        scenario.Dispatcher.On<DownloadAttachmentQuery>(_ => throw new InvalidOperationException("gone"));
        await scenario.StartAsync();

        await scenario.ViewModel.Messages[0].Attachments[0].SaveCommand.ExecuteAsync(null);

        scenario.ViewModel.StatusText.Should().Contain("gone");
    }

    /// <summary>
    /// Verifies opening an attachment downloads it and hands it to the system.
    /// </summary>
    [Fact]
    public async Task AttachmentOpenCommand_Document_DownloadsAndOpensIt()
    {
        var scenario = new Scenario();
        scenario.Messages[1].AddAttachment("report.pdf", "application/pdf", 3);
        scenario.Dispatcher.On<DownloadAttachmentQuery>(_ => new DownloadedAttachment("report.pdf", "application/pdf", new byte[] { 7, 8, 9 }));
        await scenario.StartAsync();

        await scenario.ViewModel.Messages[0].Attachments[0].OpenCommand.ExecuteAsync(null);

        var opened = scenario.Dialogs.OpenedAttachments.Should().ContainSingle().Subject;
        opened.FileName.Should().Be("report.pdf");
        opened.Content.Should().Equal(7, 8, 9);
        scenario.ViewModel.StatusText.Should().Contain("report.pdf");
    }

    /// <summary>
    /// Verifies a program is neither downloaded nor opened, and the user is told to save it instead.
    /// </summary>
    [Fact]
    public async Task AttachmentOpenCommand_Program_DownloadsNothingAndExplains()
    {
        var scenario = new Scenario();
        scenario.Messages[1].AddAttachment("invoice.pdf.exe", "application/pdf", 3);
        await scenario.StartAsync();

        await scenario.ViewModel.Messages[0].Attachments[0].OpenCommand.ExecuteAsync(null);

        scenario.Dispatcher.Sent<DownloadAttachmentQuery>().Should().BeEmpty();
        scenario.Dialogs.OpenedAttachments.Should().BeEmpty();
        scenario.ViewModel.StatusText.Should().Contain("invoice.pdf.exe").And.Contain("下载");
    }

    /// <summary>
    /// Verifies a failing download is reported and nothing is opened.
    /// </summary>
    [Fact]
    public async Task AttachmentOpenCommand_DownloadFails_ReportsError()
    {
        var scenario = new Scenario();
        scenario.Messages[1].AddAttachment("report.pdf", "application/pdf", 3);
        scenario.Dispatcher.On<DownloadAttachmentQuery>(_ => throw new InvalidOperationException("gone"));
        await scenario.StartAsync();

        await scenario.ViewModel.Messages[0].Attachments[0].OpenCommand.ExecuteAsync(null);

        scenario.Dialogs.OpenedAttachments.Should().BeEmpty();
        scenario.ViewModel.StatusText.Should().Contain("gone");
    }

    /// <summary>
    /// Verifies a refusal by the system is reported.
    /// </summary>
    [Fact]
    public async Task AttachmentOpenCommand_SystemRefuses_ReportsIt()
    {
        var scenario = new Scenario();
        scenario.Messages[1].AddAttachment("data.xyz", "application/octet-stream", 3);
        scenario.Dialogs.OpenAttachmentResult = false;
        scenario.Dispatcher.On<DownloadAttachmentQuery>(_ => new DownloadedAttachment("data.xyz", "application/octet-stream", new byte[] { 1 }));
        await scenario.StartAsync();

        await scenario.ViewModel.Messages[0].Attachments[0].OpenCommand.ExecuteAsync(null);

        scenario.ViewModel.StatusText.Should().Contain("无法打开").And.Contain("data.xyz");
    }

    /// <summary>
    /// Verifies a refresh picks up folders that appeared after the first load without losing the selection.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_NewFolderAppears_AddsItAndKeepsSelection()
    {
        var scenario = new Scenario();
        await scenario.StartInInboxAsync();
        var drafts = TestData.Folder(scenario.Account, "Drafts", FolderRole.Drafts);
        scenario.Dispatcher.On<GetFoldersQuery>(_ => new List<MailFolder> { scenario.Sent, scenario.Inbox, drafts });

        await scenario.ViewModel.RefreshAsync();
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.Accounts[0].Folders.Select(f => f.Name).Should().Equal("收件箱", "草稿", "已发送");
        scenario.ViewModel.SelectedNode.Should().BeOfType<FolderNodeViewModel>().Which.Folder.Id.Should().Be(scenario.Inbox.Id);
    }

    /// <summary>
    /// Verifies a refresh keeps the selected item object (and never clears the selection), so the open page is not reloaded.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task RefreshAsync_SelectedMessageStillListed_KeepsSameItemAndNeverClearsSelection()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];
        scenario.ViewModel.SelectedMessage = item;
        await scenario.ViewModel.WhenIdleAsync();
        var readCommands = scenario.Dispatcher.Sent<SetMessageReadCommand>().Count;
        var selections = new List<MessageItemViewModel?>();
        scenario.ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.SelectedMessage))
            {
                selections.Add(scenario.ViewModel.SelectedMessage);
            }
        };

        await scenario.ViewModel.RefreshAsync();
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.SelectedMessage.Should().BeSameAs(item);
        scenario.ViewModel.Messages.Should().Contain(item);
        selections.Should().BeEmpty();
        scenario.Dispatcher.Sent<SetMessageReadCommand>().Count.Should().Be(readCommands);
    }

    /// <summary>
    /// Verifies a refresh keeps per-message state and applies changed read state, flags and labels from the fresh data.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task RefreshAsync_FreshCopyChanged_UpdatesKeptItem()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages.Single(m => m.Id == scenario.Messages[0].Id);
        item.AllowRemoteImages = true;
        var fresh = TestData.Message(scenario.Account, scenario.Inbox, 1, "Hello 1");
        typeof(MailMessage).GetProperty(nameof(MailMessage.Id))!.SetValue(fresh, scenario.Messages[0].Id);
        fresh.AddLabel(scenario.Work);
        fresh.SetFlagged(true);
        scenario.Messages[0] = fresh;

        await scenario.ViewModel.RefreshAsync();
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.Messages.Should().Contain(item);
        item.AllowRemoteImages.Should().BeTrue();
        item.IsFlagged.Should().BeTrue();
        item.Labels.Should().ContainSingle().Which.Name.Should().Be("Work");
    }

    /// <summary>
    /// Verifies a refresh adds new messages in order, drops vanished ones and clears the selection only when its message is gone.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task RefreshAsync_ListChanged_ReordersAndClearsSelectionOnlyWhenGone()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var kept = scenario.ViewModel.Messages.Single(m => m.Subject == "Hello 2");
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages.Single(m => m.Subject == "Hello 1");
        var newest = TestData.Message(scenario.Account, scenario.Inbox, 3, "Hello 3");
        scenario.Messages.RemoveAt(0);
        scenario.Messages.Add(newest);

        await scenario.ViewModel.RefreshAsync();
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.Messages.Select(m => m.Subject).Should().Equal(
            scenario.Messages.OrderByDescending(m => m.SentAt).Select(m => m.Subject));
        scenario.ViewModel.Messages.Should().Contain(kept);
        scenario.ViewModel.SelectedMessage.Should().BeNull();
    }

    /// <summary>
    /// Verifies a failure that is only shown in the status line is also written to the log as an error.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task RefreshAsync_QueryFails_LogsErrorAndShowsStatus()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        scenario.Dispatcher.On<GetFoldersQuery>(_ => throw new InvalidOperationException("db is gone"));

        await scenario.ViewModel.RefreshAsync();

        scenario.ViewModel.StatusText.Should().Contain("db is gone");
        var entry = scenario.Logger.Entries.Should().ContainSingle(e => e.Level == Microsoft.Extensions.Logging.LogLevel.Error).Which;
        entry.Exception.Should().BeOfType<InvalidOperationException>();
    }

    /// <summary>
    /// Verifies the tree starts with the unified inbox, then accounts, then labels.
    /// </summary>
    [Fact]
    public async Task Initialize_AddsUnifiedInboxNodeFirst()
    {
        var scenario = new Scenario();

        await scenario.StartAsync();

        var roots = scenario.ViewModel.TreeRoots;
        roots.Should().HaveCount(3);
        roots[0].Should().BeOfType<UnifiedInboxNodeViewModel>().Which.Name.Should().Be("统一收件箱");
        roots[1].Should().BeOfType<AccountNodeViewModel>().Which.Account.Id.Should().Be(scenario.Account.Id);
        roots[2].Should().BeOfType<LabelSectionNodeViewModel>().Which.Children.Should().ContainSingle()
            .Which.Should().BeOfType<LabelNodeViewModel>().Which.Name.Should().Be("Work");
        scenario.ViewModel.Accounts.Should().ContainSingle();
    }

    /// <summary>
    /// Verifies selecting the unified inbox loads the cross-account listing.
    /// </summary>
    [Fact]
    public async Task SelectUnifiedInbox_LoadsUnifiedInboxQuery()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();

        scenario.ViewModel.SelectedNode = scenario.ViewModel.TreeRoots[0];
        await scenario.ViewModel.WhenIdleAsync();

        scenario.Dispatcher.Sent<GetUnifiedInboxQuery>().Should().ContainSingle().Which.Skip.Should().Be(0);
        scenario.ViewModel.Messages.Should().HaveCount(2);
    }

    /// <summary>
    /// Verifies the unified inbox has one expanded child per account, showing the account's inbox count.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task Initialize_UnifiedInbox_HasOneChildPerAccountWithInboxUnread()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();

        var child = scenario.ViewModel.UnifiedInbox.Children.Should().ContainSingle().Subject;
        child.AccountNode.Should().BeSameAs(scenario.ViewModel.Accounts[0]);
        child.InboxFolder!.Folder.Id.Should().Be(scenario.Inbox.Id);
        child.UnreadCount.Should().Be(scenario.ViewModel.Accounts[0].UnreadCount);
        scenario.ViewModel.UnifiedInbox.IsExpanded.Should().BeTrue();
    }

    /// <summary>
    /// Verifies selecting the child of an account lists the inbox of that account only.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SelectUnifiedInboxChild_LoadsInboxOfThatAccount()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();

        scenario.ViewModel.SelectedNode = scenario.ViewModel.UnifiedInbox.Children[0];
        await scenario.ViewModel.WhenIdleAsync();

        var query = scenario.Dispatcher.Sent<GetMessagesQuery>().Should().ContainSingle().Subject;
        query.AccountId.Should().Be(scenario.Account.Id);
        query.FolderId.Should().Be(scenario.Inbox.Id);
        scenario.ViewModel.Messages.Should().HaveCount(2);
    }

    /// <summary>
    /// Verifies a search from the child of an account is limited to that account and offers no folder scope.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SelectUnifiedInboxChild_SearchScopeIsThatAccount()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();

        scenario.ViewModel.SelectedNode = scenario.ViewModel.UnifiedInbox.Children[0];
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.Filter.CanSearchAccount.Should().BeTrue();
        scenario.ViewModel.Filter.CanSearchFolder.Should().BeFalse();
        scenario.ViewModel.Filter.BuildCriteria("x", scenario.ViewModel.SelectedNode, TimeZoneInfo.Utc)
            .AccountId.Should().Be(scenario.Account.Id);
    }

    /// <summary>
    /// Verifies the child of a removed account disappears and a selection on it falls back to the unified inbox.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task Reload_AccountRemoved_DropsChildAndClearsSelection()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        scenario.ViewModel.SelectedNode = scenario.ViewModel.UnifiedInbox.Children[0];
        await scenario.ViewModel.WhenIdleAsync();
        scenario.HasAccount = false;

        await scenario.ViewModel.RefreshAsync();

        scenario.ViewModel.UnifiedInbox.Children.Should().BeEmpty();
        scenario.ViewModel.SelectedNode.Should().BeNull();
    }

    /// <summary>
    /// Verifies removing one of two accounts drops its child and selects the unified inbox when its child was selected.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task Reload_SelectedChildAccountRemoved_FallsBackToUnifiedInbox()
    {
        var scenario = new Scenario();
        var second = TestData.Account("second@example.com");
        var accounts = new List<MailAccount> { scenario.Account, second };
        scenario.Dispatcher.On<GetAccountsQuery>(_ => accounts.ToList());
        await scenario.StartAsync();
        scenario.ViewModel.UnifiedInbox.Children.Should().HaveCount(2);
        scenario.ViewModel.SelectedNode = scenario.ViewModel.UnifiedInbox.Children[1];
        await scenario.ViewModel.WhenIdleAsync();
        accounts.Remove(second);

        await scenario.ViewModel.RefreshAsync();

        scenario.ViewModel.UnifiedInbox.Children.Select(c => c.Account.Id).Should().Equal(scenario.Account.Id);
        scenario.ViewModel.SelectedNode.Should().BeSameAs(scenario.ViewModel.UnifiedInbox);
    }

    /// <summary>
    /// Verifies a rebuilt folder list keeps a selected child and its list, and keeps a shown search instead of dropping it.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task Reload_FoldersRebuiltWhileChildSelected_KeepsChildAndSearch()
    {
        var scenario = new Scenario();
        var folders = new List<MailFolder> { scenario.Sent, scenario.Inbox };
        scenario.Dispatcher.On<GetFoldersQuery>(q => q.AccountId == scenario.Account.Id ? folders.ToList() : []);
        await scenario.StartAsync();
        var child = scenario.ViewModel.UnifiedInbox.Children[0];
        scenario.ViewModel.SelectedNode = child;
        await scenario.ViewModel.WhenIdleAsync();
        scenario.ViewModel.SearchText = "Hello 1";
        await scenario.ViewModel.SearchCommand.ExecuteAsync(null);
        scenario.ViewModel.Messages.Should().ContainSingle();
        folders.Add(TestData.Folder(scenario.Account, "Archive", FolderRole.Archive));

        await scenario.ViewModel.RefreshAsync();

        scenario.ViewModel.SelectedNode.Should().BeSameAs(child);
        scenario.ViewModel.SearchText.Should().Be("Hello 1");
        scenario.ViewModel.Messages.Should().ContainSingle();
        child.InboxFolder!.Folder.Id.Should().Be(scenario.Inbox.Id);
    }

    /// <summary>
    /// Verifies selecting a label loads the messages carrying it.
    /// </summary>
    [Fact]
    public async Task SelectLabel_LoadsMessagesByLabelQuery()
    {
        var scenario = new Scenario();
        scenario.Messages[0].AddLabel(scenario.Work);
        await scenario.StartAsync();

        scenario.ViewModel.SelectedNode = scenario.ViewModel.LabelNodes.Single();
        await scenario.ViewModel.WhenIdleAsync();

        scenario.Dispatcher.Sent<GetMessagesByLabelQuery>().Should().ContainSingle().Which.LabelId.Should().Be(scenario.Work.Id);
        scenario.ViewModel.Messages.Should().ContainSingle();
        scenario.ViewModel.Messages[0].Labels.Should().ContainSingle().Which.Name.Should().Be("Work");
    }

    /// <summary>
    /// Verifies the label section is the last root, also after the labels were rebuilt.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task RefreshAsync_LabelsChanged_KeepsTheLabelSectionLast()
    {
        var scenario = new Scenario();
        var stored = new List<Label> { scenario.Work };
        scenario.Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)stored.ToList());
        await scenario.StartAsync();
        var firstSection = scenario.ViewModel.LabelSection;
        scenario.ViewModel.TreeRoots[^1].Should().BeSameAs(firstSection);

        stored.Add(Label.Create("Later", "#1E88E5"));
        await scenario.ViewModel.RefreshAsync();

        scenario.ViewModel.LabelSection.Should().NotBeSameAs(firstSection);
        scenario.ViewModel.TreeRoots.Should().ContainSingle(r => r is LabelSectionNodeViewModel);
        scenario.ViewModel.TreeRoots[^1].Should().BeSameAs(scenario.ViewModel.LabelSection);
    }

    /// <summary>
    /// Verifies searching from the unified inbox is not restricted to one account.
    /// </summary>
    [Fact]
    public async Task Search_FromUnifiedInbox_SearchesAllAccounts()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        scenario.ViewModel.SelectedNode = scenario.ViewModel.TreeRoots[0];
        scenario.ViewModel.SearchText = "Hello";

        await scenario.ViewModel.SearchCommand.ExecuteAsync(null);

        scenario.Dispatcher.Sent<SearchMessagesQuery>().Should().ContainSingle().Which.Criteria.AccountId.Should().BeNull();
    }

    /// <summary>
    /// Verifies a cancelled confirmation sends nothing and keeps the list.
    /// </summary>
    [Fact]
    public async Task DeleteSelected_Cancelled_SendsNothing()
    {
        var scenario = new Scenario();
        scenario.Dialogs.ConfirmResult = false;
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];

        await scenario.ViewModel.DeleteSelectedCommand.ExecuteAsync(null);

        scenario.Dialogs.Confirmations.Should().ContainSingle();
        scenario.Dispatcher.Sent<DeleteMessagesCommand>().Should().BeEmpty();
        scenario.ViewModel.Messages.Should().HaveCount(2);
    }

    /// <summary>
    /// Verifies deleting a message that sits in the Trash folder warns about permanent deletion and names the subject.
    /// </summary>
    [Fact]
    public async Task DeleteSelected_MessageInTrashFolder_ConfirmsPermanentDeletionWithSubject()
    {
        var scenario = new Scenario();
        var trash = TestData.Folder(scenario.Account, "Trash", FolderRole.Trash);
        scenario.Dispatcher.On<GetFoldersQuery>(_ => new List<MailFolder> { scenario.Inbox, trash });
        scenario.Messages.Add(TestData.Message(scenario.Account, trash, 3, "Old news"));
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages.Single(m => m.Subject == "Old news");

        await scenario.ViewModel.DeleteSelectedCommand.ExecuteAsync(null);

        var confirmation = scenario.Dialogs.Confirmations.Should().ContainSingle().Which;
        confirmation.Message.Should().Contain("永久删除").And.Contain("Old news");
        confirmation.OkText.Should().Be("删除");
    }

    /// <summary>
    /// Verifies an account without a Trash folder gets the permanent-deletion warning.
    /// </summary>
    [Fact]
    public async Task DeleteSelected_AccountWithoutTrash_ConfirmsPermanentDeletionWithSubject()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
        var subject = scenario.ViewModel.SelectedMessage.Subject;

        await scenario.ViewModel.DeleteSelectedCommand.ExecuteAsync(null);

        var message = scenario.Dialogs.Confirmations.Should().ContainSingle().Which.Message;
        message.Should().Contain("永久删除").And.Contain(subject);
    }

    /// <summary>
    /// Verifies a message outside Trash in an account that has a Trash folder is described as moved, not permanent.
    /// </summary>
    [Fact]
    public async Task DeleteSelected_AccountWithTrash_ConfirmsMoveToTrashWithSubject()
    {
        var scenario = new Scenario();
        var trash = TestData.Folder(scenario.Account, "Trash", FolderRole.Trash);
        scenario.Dispatcher.On<GetFoldersQuery>(_ => new List<MailFolder> { scenario.Inbox, trash });
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
        var subject = scenario.ViewModel.SelectedMessage.Subject;

        await scenario.ViewModel.DeleteSelectedCommand.ExecuteAsync(null);

        var message = scenario.Dialogs.Confirmations.Should().ContainSingle().Which.Message;
        message.Should().Contain("已删除文件夹").And.Contain(subject).And.NotContain("永久");
    }

    /// <summary>
    /// Verifies a confirmed delete queues the message, removes it at once and selects the next one.
    /// </summary>
    [Fact]
    public async Task DeleteSelected_Confirmed_SendsCommandRemovesAndSelectsNext()
    {
        var scenario = new Scenario();
        scenario.Dialogs.ConfirmResult = true;
        scenario.Dispatcher.On<DeleteMessagesCommand>(c =>
        {
            scenario.Messages.RemoveAll(m => c.Messages.Any(k => k.MessageId == m.Id));
            return c.Messages.Count;
        });
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];
        var next = scenario.ViewModel.Messages[1];
        scenario.ViewModel.SelectedMessage = item;

        await scenario.ViewModel.DeleteSelectedCommand.ExecuteAsync(null);

        var sent = scenario.Dispatcher.Sent<DeleteMessagesCommand>().Should().ContainSingle().Which;
        sent.Messages.Should().Equal(new MessageKey(scenario.Account.Id, item.Id));
        scenario.ViewModel.Messages.Should().Equal(next);
        scenario.ViewModel.SelectedMessage.Should().BeSameAs(next);
        scenario.ViewModel.StatusText.Should().Be("正在后台删除 1 封邮件");
    }

    /// <summary>
    /// Verifies several selected messages are confirmed once, with their number, and queued together.
    /// </summary>
    [Fact]
    public async Task DeleteSelected_MultipleMessages_ConfirmsOnceAndQueuesAll()
    {
        var scenario = new Scenario();
        scenario.Dialogs.ConfirmResult = true;
        var trash = TestData.Folder(scenario.Account, "Trash", FolderRole.Trash);
        scenario.Dispatcher.On<GetFoldersQuery>(_ => new List<MailFolder> { scenario.Inbox, trash });
        scenario.Dispatcher.On<DeleteMessagesCommand>(c =>
        {
            scenario.Messages.Clear();
            return c.Messages.Count;
        });
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
        scenario.ViewModel.SelectedMessages.Clear();
        foreach (var item in scenario.ViewModel.Messages)
        {
            scenario.ViewModel.SelectedMessages.Add(item);
        }

        await scenario.ViewModel.DeleteSelectedCommand.ExecuteAsync(null);

        scenario.Dialogs.Confirmations.Should().ContainSingle().Which.Message.Should().StartWith("2 封邮件").And.Contain("已删除文件夹");
        scenario.Dispatcher.Sent<DeleteMessagesCommand>().Should().ContainSingle().Which.Messages.Should().HaveCount(2);
        scenario.ViewModel.Messages.Should().BeEmpty();
        scenario.ViewModel.SelectedMessage.Should().BeNull();
        scenario.ViewModel.SelectedMessages.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies a selection mixing Trash and other folders says how many are lost for good.
    /// </summary>
    [Fact]
    public async Task DeleteSelected_MixedSelection_ConfirmsBothCounts()
    {
        var scenario = new Scenario();
        var trash = TestData.Folder(scenario.Account, "Trash", FolderRole.Trash);
        scenario.Dispatcher.On<GetFoldersQuery>(_ => new List<MailFolder> { scenario.Inbox, trash });
        scenario.Messages.Add(TestData.Message(scenario.Account, trash, 3, "Old news"));
        await scenario.StartAsync();
        foreach (var item in scenario.ViewModel.Messages)
        {
            scenario.ViewModel.SelectedMessages.Add(item);
        }

        await scenario.ViewModel.DeleteSelectedCommand.ExecuteAsync(null);

        scenario.Dialogs.Confirmations.Should().ContainSingle().Which.Message.Should().StartWith("2 封邮件").And.Contain("另有 1 封将永久删除");
    }

    /// <summary>
    /// Verifies messages that go to Trash are deleted without a question when the confirmation is switched off.
    /// </summary>
    [Fact]
    public async Task DeleteSelected_ConfirmationOffAndMovesToTrash_DeletesWithoutAsking()
    {
        var scenario = new Scenario();
        scenario.Settings.ConfirmBeforeDelete = false;
        var trash = TestData.Folder(scenario.Account, "Trash", FolderRole.Trash);
        scenario.Dispatcher.On<GetFoldersQuery>(_ => new List<MailFolder> { scenario.Inbox, trash });
        scenario.Dispatcher.On<DeleteMessagesCommand>(c => c.Messages.Count);
        await scenario.StartAsync();
        foreach (var item in scenario.ViewModel.Messages)
        {
            scenario.ViewModel.SelectedMessages.Add(item);
        }

        await scenario.ViewModel.DeleteSelectedCommand.ExecuteAsync(null);

        scenario.Dialogs.Confirmations.Should().BeEmpty();
        scenario.Dispatcher.Sent<DeleteMessagesCommand>().Should().ContainSingle().Which.Messages.Should().HaveCount(2);
    }

    /// <summary>
    /// Verifies a permanent deletion, also as part of a mixed selection, is confirmed although the setting is off.
    /// </summary>
    /// <param name="mixed">Whether a message outside Trash is selected too.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteSelected_ConfirmationOffButPermanent_StillAsks(bool mixed)
    {
        var scenario = new Scenario();
        scenario.Settings.ConfirmBeforeDelete = false;
        var trash = TestData.Folder(scenario.Account, "Trash", FolderRole.Trash);
        scenario.Dispatcher.On<GetFoldersQuery>(_ => new List<MailFolder> { scenario.Inbox, trash });
        scenario.Messages.Add(TestData.Message(scenario.Account, trash, 3, "Old news"));
        await scenario.StartAsync();
        foreach (var item in scenario.ViewModel.Messages.Where(m => mixed || m.Subject == "Old news"))
        {
            scenario.ViewModel.SelectedMessages.Add(item);
        }

        await scenario.ViewModel.DeleteSelectedCommand.ExecuteAsync(null);

        scenario.Dialogs.Confirmations.Should().ContainSingle().Which.Message.Should().Contain("永久删除");
        scenario.Dispatcher.Sent<DeleteMessagesCommand>().Should().BeEmpty();
    }

    /// <summary>
    /// Verifies an account without a Trash folder is still asked although the setting is off.
    /// </summary>
    [Fact]
    public async Task DeleteSelected_ConfirmationOffAndNoTrashFolder_StillAsks()
    {
        var scenario = new Scenario();
        scenario.Settings.ConfirmBeforeDelete = false;
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];

        await scenario.ViewModel.DeleteSelectedCommand.ExecuteAsync(null);

        scenario.Dialogs.Confirmations.Should().ContainSingle().Which.Message.Should().Contain("永久删除");
        scenario.Dispatcher.Sent<DeleteMessagesCommand>().Should().BeEmpty();
    }

    /// <summary>
    /// Verifies a further delete can start while an earlier one has not finished.
    /// </summary>
    [Fact]
    public async Task DeleteSelected_EarlierDeleteStillRunning_CanDeleteTheNext()
    {
        var scenario = new Scenario();
        scenario.Dialogs.ConfirmResult = true;
        var release = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Dispatcher.OnAsync<DeleteMessagesCommand>((_, _) => release.Task);
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];

        var first = scenario.ViewModel.DeleteSelectedCommand.ExecuteAsync(null);
        scenario.ViewModel.DeleteSelectedCommand.CanExecute(null).Should().BeTrue();
        var second = scenario.ViewModel.DeleteSelectedCommand.ExecuteAsync(null);

        scenario.Dispatcher.Sent<DeleteMessagesCommand>().Should().HaveCount(2);
        scenario.Messages.Clear();
        release.SetResult(1);
        await Task.WhenAll(first, second);
        scenario.ViewModel.Messages.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies that when the deletion cannot be queued the message comes back and the error is shown.
    /// </summary>
    [Fact]
    public async Task DeleteSelected_QueueingFails_RestoresMessageAndShowsError()
    {
        var scenario = new Scenario();
        scenario.Dialogs.ConfirmResult = true;
        scenario.Dispatcher.On<DeleteMessagesCommand>(_ => throw new IOException("disk full"));
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];

        await scenario.ViewModel.DeleteSelectedCommand.ExecuteAsync(null);

        scenario.ViewModel.Messages.Should().HaveCount(2);
        scenario.ViewModel.StatusText.Should().Contain("disk full").And.Contain("删除邮件失败");
    }

    /// <summary>
    /// Verifies the move menu offers the other folders of the selected message's account, and nothing without a selection.
    /// </summary>
    [Fact]
    public async Task MoveTargets_SelectedMessage_ListsTheOtherFoldersOfItsAccount()
    {
        var scenario = new Scenario();
        var archive = TestData.Folder(scenario.Account, "Archive", FolderRole.Archive);
        var trash = TestData.Folder(scenario.Account, "Trash", FolderRole.Trash);
        scenario.Dispatcher.On<GetFoldersQuery>(_ => new List<MailFolder> { trash, scenario.Inbox, archive });
        await scenario.StartAsync();
        scenario.ViewModel.RefreshMoveTargets();
        scenario.ViewModel.CanMove.Should().BeFalse();

        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
        scenario.ViewModel.RefreshMoveTargets();

        scenario.ViewModel.CanMove.Should().BeTrue();
        scenario.ViewModel.MoveTargets.Select(t => t.Folder.Folder.Id).Should().Equal(archive.Id, trash.Id);
        scenario.ViewModel.MoveTargets[0].Name.Should().Be("归档");
    }

    /// <summary>
    /// Verifies a selection from several folders may be moved into any of them.
    /// </summary>
    [Fact]
    public async Task MoveTargets_SelectionFromSeveralFolders_ListsEveryFolder()
    {
        var scenario = new Scenario();
        var trash = TestData.Folder(scenario.Account, "Trash", FolderRole.Trash);
        scenario.Dispatcher.On<GetFoldersQuery>(_ => new List<MailFolder> { scenario.Inbox, trash });
        scenario.Messages.Add(TestData.Message(scenario.Account, trash, 3, "Old news"));
        scenario.Dispatcher.On<GetMessagesQuery>(_ => scenario.Messages.ToList());
        scenario.Dispatcher.On<MoveMessagesCommand>(c => c.MessageIds.Count);
        await scenario.StartAsync();
        foreach (var item in scenario.ViewModel.Messages)
        {
            scenario.ViewModel.SelectedMessages.Add(item);
        }

        scenario.ViewModel.RefreshMoveTargets();
        var target = scenario.ViewModel.MoveTargets.Single(t => t.Folder.Folder.Id == trash.Id);
        scenario.ViewModel.MoveTargets.Should().HaveCount(2);
        await scenario.ViewModel.MoveSelectedCommand.ExecuteAsync(target.Folder);

        // The message already in the target is left out.
        scenario.Dispatcher.Sent<MoveMessagesCommand>().Should().ContainSingle().Which.MessageIds.Should().HaveCount(2);
    }

    /// <summary>
    /// Verifies a selection spanning several accounts cannot be moved.
    /// </summary>
    [Fact]
    public async Task MoveTargets_SelectionFromSeveralAccounts_IsEmpty()
    {
        var scenario = new Scenario();
        var other = TestData.Account("other@example.com");
        scenario.Messages.Add(TestData.Message(other, TestData.Folder(other, "INBOX", FolderRole.Inbox), 3, "Elsewhere"));
        scenario.Dispatcher.On<GetMessagesQuery>(_ => scenario.Messages.ToList());
        await scenario.StartAsync();

        foreach (var item in scenario.ViewModel.Messages)
        {
            scenario.ViewModel.SelectedMessages.Add(item);
        }

        scenario.ViewModel.RefreshMoveTargets();

        scenario.ViewModel.MoveTargets.Should().BeEmpty();
        scenario.ViewModel.CanMove.Should().BeFalse();
    }

    /// <summary>
    /// Verifies moving asks nothing, queues the message, removes it at once and selects the next one.
    /// </summary>
    [Fact]
    public async Task MoveSelected_TargetFolder_SendsCommandRemovesAndSelectsNext()
    {
        var scenario = new Scenario();
        var archive = TestData.Folder(scenario.Account, "Archive", FolderRole.Archive);
        scenario.Dispatcher.On<GetFoldersQuery>(_ => new List<MailFolder> { scenario.Inbox, archive });
        scenario.Dispatcher.On<MoveMessagesCommand>(c =>
        {
            scenario.Messages.RemoveAll(m => c.MessageIds.Contains(m.Id));
            return c.MessageIds.Count;
        });
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];
        var next = scenario.ViewModel.Messages[1];
        scenario.ViewModel.SelectedMessage = item;

        scenario.ViewModel.RefreshMoveTargets();

        await scenario.ViewModel.MoveSelectedCommand.ExecuteAsync(scenario.ViewModel.MoveTargets.Single().Folder);

        var sent = scenario.Dispatcher.Sent<MoveMessagesCommand>().Should().ContainSingle().Which;
        sent.AccountId.Should().Be(scenario.Account.Id);
        sent.MessageIds.Should().Equal(item.Id);
        sent.TargetFolderId.Should().Be(archive.Id);
        scenario.Dialogs.Confirmations.Should().BeEmpty();
        scenario.ViewModel.Messages.Should().Equal(next);
        scenario.ViewModel.SelectedMessage.Should().BeSameAs(next);
        scenario.ViewModel.StatusText.Should().Be("正在后台将 1 封邮件移动到“归档”");
    }

    /// <summary>
    /// Verifies that when the move cannot be queued the message comes back and the error is shown.
    /// </summary>
    [Fact]
    public async Task MoveSelected_QueueingFails_RestoresMessageAndShowsError()
    {
        var scenario = new Scenario();
        var archive = TestData.Folder(scenario.Account, "Archive", FolderRole.Archive);
        scenario.Dispatcher.On<GetFoldersQuery>(_ => new List<MailFolder> { scenario.Inbox, archive });
        scenario.Dispatcher.On<MoveMessagesCommand>(_ => throw new IOException("disk full"));
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];

        scenario.ViewModel.RefreshMoveTargets();

        await scenario.ViewModel.MoveSelectedCommand.ExecuteAsync(scenario.ViewModel.MoveTargets.Single().Folder);

        scenario.ViewModel.Messages.Should().HaveCount(2);
        scenario.ViewModel.StatusText.Should().Contain("disk full").And.Contain("移动邮件失败");
    }

    /// <summary>
    /// Verifies archiving asks nothing, queues the move to the archive folder, removes the message and selects the next one.
    /// </summary>
    [Fact]
    public async Task ArchiveSelected_ArchiveFolder_SendsMoveRemovesAndSelectsNext()
    {
        var scenario = new Scenario();
        var archive = TestData.Folder(scenario.Account, "Archive", FolderRole.Archive);
        scenario.Dispatcher.On<GetFoldersQuery>(_ => new List<MailFolder> { scenario.Inbox, archive });
        scenario.Dispatcher.On<MoveMessagesCommand>(c =>
        {
            scenario.Messages.RemoveAll(m => c.MessageIds.Contains(m.Id));
            return c.MessageIds.Count;
        });
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];
        var next = scenario.ViewModel.Messages[1];
        scenario.ViewModel.ArchiveSelectedCommand.CanExecute(null).Should().BeFalse();
        scenario.ViewModel.SelectedMessage = item;
        scenario.ViewModel.ArchiveSelectedCommand.CanExecute(null).Should().BeTrue();

        await scenario.ViewModel.ArchiveSelectedCommand.ExecuteAsync(null);

        var sent = scenario.Dispatcher.Sent<MoveMessagesCommand>().Should().ContainSingle().Which;
        sent.AccountId.Should().Be(scenario.Account.Id);
        sent.MessageIds.Should().Equal(item.Id);
        sent.TargetFolderId.Should().Be(archive.Id);
        scenario.Dialogs.Confirmations.Should().BeEmpty();
        scenario.ViewModel.Messages.Should().Equal(next);
        scenario.ViewModel.SelectedMessage.Should().BeSameAs(next);
        scenario.ViewModel.StatusText.Should().Be("正在后台归档 1 封邮件");
    }

    /// <summary>
    /// Verifies a selection spanning accounts goes to the archive folder of each, leaving out messages already there.
    /// </summary>
    [Fact]
    public async Task ArchiveSelected_SeveralAccounts_MovesEachToItsOwnArchive()
    {
        var scenario = new Scenario();
        var other = TestData.Account("other@example.com");
        other.ChangeArchiveFolder("Done");
        var archive = TestData.Folder(scenario.Account, "Archive", FolderRole.Archive);
        var otherInbox = TestData.Folder(other, "INBOX", FolderRole.Inbox);
        var done = TestData.Folder(other, "Done", FolderRole.Other);
        scenario.Dispatcher.On<GetAccountsQuery>(_ => new List<MailAccount> { scenario.Account, other });
        scenario.Dispatcher.On<GetFoldersQuery>(q => q.AccountId == other.Id
            ? new List<MailFolder> { otherInbox, done }
            : new List<MailFolder> { scenario.Inbox, archive });
        scenario.Messages.Add(TestData.Message(other, otherInbox, 3, "Elsewhere"));
        scenario.Messages.Add(TestData.Message(other, done, 4, "Already archived"));
        scenario.Dispatcher.On<GetUnifiedInboxQuery>(_ => scenario.Messages.ToList());
        scenario.Dispatcher.On<MoveMessagesCommand>(c => c.MessageIds.Count);
        await scenario.StartAsync();
        foreach (var item in scenario.ViewModel.Messages)
        {
            scenario.ViewModel.SelectedMessages.Add(item);
        }

        await scenario.ViewModel.ArchiveSelectedCommand.ExecuteAsync(null);

        var sent = scenario.Dispatcher.Sent<MoveMessagesCommand>();
        sent.Should().HaveCount(2);
        var first = sent.Single(c => c.AccountId == scenario.Account.Id);
        first.TargetFolderId.Should().Be(archive.Id);
        first.MessageIds.Should().HaveCount(2);
        var second = sent.Single(c => c.AccountId == other.Id);
        second.TargetFolderId.Should().Be(done.Id);
        second.MessageIds.Should().ContainSingle();
        scenario.ViewModel.StatusText.Should().Be("正在后台归档 3 封邮件");
    }

    /// <summary>
    /// Verifies archive is unavailable without an archive folder, also when the chosen one is gone.
    /// </summary>
    /// <param name="chosen">The folder chosen in the account settings.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("Gone")]
    public async Task ArchiveSelected_NoArchiveFolder_CannotExecute(string? chosen)
    {
        var scenario = new Scenario();
        scenario.Account.ChangeArchiveFolder(chosen);
        var folders = new List<MailFolder> { scenario.Inbox };
        if (chosen is not null)
        {
            folders.Add(TestData.Folder(scenario.Account, "Archive", FolderRole.Archive));
        }

        scenario.Dispatcher.On<GetFoldersQuery>(_ => folders);
        await scenario.StartAsync();

        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];

        scenario.ViewModel.ArchiveSelectedCommand.CanExecute(null).Should().BeFalse();
    }

    /// <summary>
    /// Verifies choosing an archive folder in the account settings enables archiving, and the dialog gets the folders.
    /// </summary>
    [Fact]
    public async Task EditAccount_ArchiveFolderChosen_EnablesArchive()
    {
        var scenario = new Scenario();
        var done = TestData.Folder(scenario.Account, "Done", FolderRole.Other);
        scenario.Dispatcher.On<GetFoldersQuery>(_ => new List<MailFolder> { scenario.Inbox, done });
        scenario.Dialogs.EditAccountResult = new UpdateAccountResult(false);
        scenario.Dialogs.OnEditAccount = () => scenario.Account.ChangeArchiveFolder("Done");
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
        scenario.ViewModel.ArchiveSelectedCommand.CanExecute(null).Should().BeFalse();
        var notified = false;
        scenario.ViewModel.ArchiveSelectedCommand.CanExecuteChanged += (_, _) => notified = true;

        await scenario.ViewModel.EditAccountCommand.ExecuteAsync(scenario.ViewModel.Accounts[0]);
        await scenario.ViewModel.WhenIdleAsync();

        scenario.Dialogs.EditedFolders.Select(f => f.Id).Should().BeEquivalentTo([scenario.Inbox.Id, done.Id]);
        notified.Should().BeTrue();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
        scenario.ViewModel.ArchiveSelectedCommand.CanExecute(null).Should().BeTrue();
    }

    /// <summary>
    /// Verifies that when archiving cannot be queued the message comes back and the error is shown.
    /// </summary>
    [Fact]
    public async Task ArchiveSelected_QueueingFails_RestoresMessageAndShowsError()
    {
        var scenario = new Scenario();
        var archive = TestData.Folder(scenario.Account, "Archive", FolderRole.Archive);
        scenario.Dispatcher.On<GetFoldersQuery>(_ => new List<MailFolder> { scenario.Inbox, archive });
        scenario.Dispatcher.On<MoveMessagesCommand>(_ => throw new IOException("disk full"));
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];

        await scenario.ViewModel.ArchiveSelectedCommand.ExecuteAsync(null);

        scenario.ViewModel.Messages.Should().HaveCount(2);
        scenario.ViewModel.StatusText.Should().Contain("disk full").And.Contain("归档邮件失败");
    }

    /// <summary>
    /// Verifies marking a folder read sends the command without asking and updates the listed rows and badges.
    /// </summary>
    [Fact]
    public async Task MarkFolderRead_UnreadFolder_UpdatesRowsAndCounts()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<MarkFolderReadCommand>(_ =>
        {
            scenario.Messages.ForEach(m => m.SetRead(true));
            return 2;
        });
        await scenario.StartAsync();
        var node = scenario.ViewModel.Accounts[0].Folders.Single(f => f.Folder.Id == scenario.Inbox.Id);
        var changed = new List<string?>();
        scenario.ViewModel.Messages[0].PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        await scenario.ViewModel.MarkFolderReadCommand.ExecuteAsync(node);
        await scenario.ViewModel.WhenIdleAsync();

        scenario.Dispatcher.Sent<MarkFolderReadCommand>().Should().ContainSingle().Which.FolderId.Should().Be(scenario.Inbox.Id);
        scenario.Dialogs.Confirmations.Should().BeEmpty();
        scenario.ViewModel.Messages.Should().OnlyContain(m => m.IsRead);
        changed.Should().Contain(nameof(MessageItemViewModel.IsUnread));
        node.UnreadCount.Should().Be(0);
        scenario.ViewModel.UnifiedInbox.UnreadCount.Should().Be(0);
    }

    /// <summary>
    /// Verifies a failure to mark a folder read is shown and leaves the rows unread.
    /// </summary>
    [Fact]
    public async Task MarkFolderRead_Fails_KeepsRowsUnreadAndShowsError()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<MarkFolderReadCommand>(_ => throw new IOException("disk full"));
        await scenario.StartAsync();
        var node = scenario.ViewModel.Accounts[0].Folders.Single(f => f.Folder.Id == scenario.Inbox.Id);

        await scenario.ViewModel.MarkFolderReadCommand.ExecuteAsync(node);
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.Messages.Should().OnlyContain(m => !m.IsRead);
        scenario.ViewModel.StatusText.Should().Contain("disk full").And.Contain("标记已读失败");
    }

    /// <summary>
    /// Verifies emptying a folder confirms with the folder and the kind of deletion, then queues it.
    /// </summary>
    /// <param name="hasTrash">Whether the account has a Trash folder.</param>
    /// <param name="expected">The text the confirmation must contain.</param>
    [Theory]
    [InlineData(true, "已删除文件夹")]
    [InlineData(false, "永久删除")]
    public async Task EmptyFolder_Confirmed_QueuesAndClearsList(bool hasTrash, string expected)
    {
        var scenario = new Scenario();
        scenario.Dialogs.ConfirmResult = true;
        if (hasTrash)
        {
            var trash = TestData.Folder(scenario.Account, "Trash", FolderRole.Trash);
            scenario.Dispatcher.On<GetFoldersQuery>(_ => new List<MailFolder> { scenario.Inbox, trash });
        }

        scenario.Dispatcher.On<EmptyFolderCommand>(_ =>
        {
            scenario.Messages.Clear();
            return true;
        });
        await scenario.StartAsync();
        var node = scenario.ViewModel.Accounts[0].Folders.Single(f => f.Folder.Id == scenario.Inbox.Id);

        await scenario.ViewModel.EmptyFolderCommand.ExecuteAsync(node);

        scenario.Dialogs.Confirmations.Should().ContainSingle().Which.Message.Should().Contain(expected).And.Contain("尚未下载");
        scenario.Dispatcher.Sent<EmptyFolderCommand>().Should().ContainSingle().Which.FolderId.Should().Be(scenario.Inbox.Id);
        scenario.ViewModel.Messages.Should().BeEmpty();
        scenario.ViewModel.StatusText.Should().StartWith("正在后台删除");
    }

    /// <summary>
    /// Verifies a cancelled confirmation leaves the folder alone.
    /// </summary>
    [Fact]
    public async Task EmptyFolder_Cancelled_SendsNothing()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();

        await scenario.ViewModel.EmptyFolderCommand.ExecuteAsync(scenario.ViewModel.Accounts[0].Folders[0]);

        scenario.Dialogs.Confirmations.Should().ContainSingle();
        scenario.Dispatcher.Sent<EmptyFolderCommand>().Should().BeEmpty();
    }

    /// <summary>
    /// Verifies All Mail is never emptied.
    /// </summary>
    [Fact]
    public async Task EmptyFolder_AllMail_DoesNothing()
    {
        var scenario = new Scenario();
        scenario.Dialogs.ConfirmResult = true;
        var allMail = TestData.Folder(scenario.Account, "All", FolderRole.AllMail);
        scenario.Dispatcher.On<GetFoldersQuery>(_ => new List<MailFolder> { scenario.Inbox, allMail });
        await scenario.StartAsync();
        var node = scenario.ViewModel.Accounts[0].Folders.Single(f => f.Folder.Id == allMail.Id);

        await scenario.ViewModel.EmptyFolderCommand.ExecuteAsync(node);

        node.CanEmpty.Should().BeFalse();
        scenario.Dialogs.Confirmations.Should().BeEmpty();
    }

    /// <summary>
    /// Creates a scenario whose account has a folder the server no longer lists.
    /// </summary>
    /// <param name="gone">Receives the folder that carries the mark.</param>
    /// <returns>The scenario, not started yet; the folder list can still be changed through the dispatcher.</returns>
    private static Scenario CreateScenarioWithVanishedFolder(out MailFolder gone)
    {
        var scenario = new Scenario();
        gone = TestData.Folder(scenario.Account, "Important", FolderRole.Other);
        gone.MarkDeletedOnServer();
        var folders = new List<MailFolder> { scenario.Inbox, gone };
        var goneFolder = gone;
        scenario.Dispatcher.On<GetFoldersQuery>(_ => folders.ToList());
        scenario.Dispatcher.On<RemoveFolderCommand>(_ =>
        {
            folders.Remove(goneFolder);
            return true;
        });
        return scenario;
    }

    /// <summary>
    /// Verifies removing a folder the server no longer lists asks first, says nothing is deleted on the server, and drops the node.
    /// </summary>
    [Fact]
    public async Task RemoveFolder_Confirmed_SendsCommandAndDropsNode()
    {
        var scenario = CreateScenarioWithVanishedFolder(out var gone);
        scenario.Dialogs.ConfirmResult = true;
        await scenario.StartAsync();
        var node = scenario.ViewModel.Accounts[0].Folders.Single(f => f.Folder.Id == gone.Id);

        await scenario.ViewModel.RemoveFolderCommand.ExecuteAsync(node);

        scenario.Dialogs.Confirmations.Should().ContainSingle().Which.Message.Should().Contain("本机").And.Contain("不会删除任何内容");
        scenario.Dispatcher.Sent<RemoveFolderCommand>().Should().ContainSingle().Which.FolderId.Should().Be(gone.Id);
        scenario.ViewModel.Accounts[0].Folders.Should().NotContain(f => f.Folder.Id == gone.Id);
        scenario.ViewModel.StatusText.Should().StartWith("已删除");
    }

    /// <summary>
    /// Verifies a cancelled confirmation keeps the folder.
    /// </summary>
    [Fact]
    public async Task RemoveFolder_Cancelled_SendsNothing()
    {
        var scenario = CreateScenarioWithVanishedFolder(out var gone);
        await scenario.StartAsync();
        var node = scenario.ViewModel.Accounts[0].Folders.Single(f => f.Folder.Id == gone.Id);

        await scenario.ViewModel.RemoveFolderCommand.ExecuteAsync(node);

        scenario.Dialogs.Confirmations.Should().ContainSingle();
        scenario.Dispatcher.Sent<RemoveFolderCommand>().Should().BeEmpty();
        scenario.ViewModel.Accounts[0].Folders.Should().Contain(f => f.Folder.Id == gone.Id);
    }

    /// <summary>
    /// Verifies a folder the server still lists cannot be removed.
    /// </summary>
    [Fact]
    public async Task RemoveFolder_FolderStillOnServer_DoesNothing()
    {
        var scenario = new Scenario();
        scenario.Dialogs.ConfirmResult = true;
        await scenario.StartAsync();
        var node = scenario.ViewModel.Accounts[0].Folders.Single(f => f.Folder.Id == scenario.Inbox.Id);

        await scenario.ViewModel.RemoveFolderCommand.ExecuteAsync(node);

        scenario.Dialogs.Confirmations.Should().BeEmpty();
        scenario.Dispatcher.Sent<RemoveFolderCommand>().Should().BeEmpty();
    }

    /// <summary>
    /// Verifies a folder the server no longer lists cannot be emptied or marked as read, and shows the mark.
    /// </summary>
    [Fact]
    public async Task FolderNode_DeletedOnServer_OffersNoServerActions()
    {
        var scenario = CreateScenarioWithVanishedFolder(out var gone);
        await scenario.StartAsync();
        var node = scenario.ViewModel.Accounts[0].Folders.Single(f => f.Folder.Id == gone.Id);
        node.UnreadCount = 3;

        node.IsDeletedOnServer.Should().BeTrue();
        node.CanEmpty.Should().BeFalse();
        node.CanMarkAllRead.Should().BeFalse();
    }

    /// <summary>
    /// Verifies messages of a folder the server no longer lists cannot be deleted, and those of other folders still can.
    /// </summary>
    [Fact]
    public async Task DeleteSelected_MessageInFolderDeletedOnServer_IsDisabled()
    {
        var scenario = new Scenario();
        scenario.Inbox.MarkDeletedOnServer();
        await scenario.StartAsync();

        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];

        scenario.ViewModel.DeleteSelectedCommand.CanExecute(null).Should().BeFalse();
        scenario.ViewModel.ArchiveSelectedCommand.CanExecute(null).Should().BeFalse();
    }

    /// <summary>
    /// Verifies a delete is not offered while the account's Trash is gone from the server, because the background delete would refuse it.
    /// </summary>
    [Fact]
    public async Task DeleteSelected_TrashDeletedOnServer_IsDisabled()
    {
        var scenario = new Scenario();
        var trash = TestData.Folder(scenario.Account, "Trash", FolderRole.Trash);
        trash.MarkDeletedOnServer();
        var folders = new List<MailFolder> { scenario.Inbox, trash };
        scenario.Dispatcher.On<GetFoldersQuery>(_ => folders.ToList());
        await scenario.StartAsync();

        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];

        scenario.ViewModel.DeleteSelectedCommand.CanExecute(null).Should().BeFalse();
    }

    /// <summary>
    /// Verifies the status line follows the background deletion, and the list is reloaded when a run ends.
    /// </summary>
    /// <param name="finished">Whether the run is over.</param>
    /// <param name="error">The reported error.</param>
    /// <param name="willRetry">Whether the deletion is retried.</param>
    /// <param name="expected">The expected start of the status text.</param>
    /// <param name="reloads">Whether the list is reloaded.</param>
    [Theory]
    [InlineData(false, null, false, "正在更新服务器：已完成 3 封，剩余 4 封", true)]
    [InlineData(true, null, false, "已在服务器上处理 3 封邮件", true)]
    [InlineData(false, "offline", true, "服务器操作失败，稍后自动重试", false)]
    [InlineData(true, "read only", false, "服务器拒绝了操作", true)]
    public async Task DeletionProgressed_Report_UpdatesStatusAndReloads(
        bool finished,
        string? error,
        bool willRetry,
        string expected,
        bool reloads)
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var loads = scenario.Dispatcher.Sent<GetUnifiedInboxQuery>().Count;

        scenario.SyncEvents.RaiseDeletion(new DeletionProgressEventArgs(scenario.Account.Id, 3, 4, finished, error, willRetry));
        await Task.WhenAll(scenario.UiThread.Invocations);
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.StatusText.Should().StartWith(expected);
        (scenario.Dispatcher.Sent<GetUnifiedInboxQuery>().Count > loads).Should().Be(reloads);
    }

    /// <summary>
    /// Verifies a batch that could not re-home moved messages synchronizes the destination folder at once, ignoring the throttle.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task DeletionProgressed_FolderToCheck_SynchronizesThatFolderDespiteThrottle()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        await SelectAsync(scenario, scenario.Sent);
        var before = scenario.Dispatcher.Sent<SyncFolderCommand>().Count(c => c.FolderId == scenario.Sent.Id);

        scenario.SyncEvents.RaiseDeletion(new DeletionProgressEventArgs(scenario.Account.Id, 1, 0, false, null, false, scenario.Sent.Id));
        await Task.WhenAll(scenario.UiThread.Invocations);
        await scenario.ViewModel.WhenIdleAsync();

        scenario.Dispatcher.Sent<SyncFolderCommand>().Count(c => c.FolderId == scenario.Sent.Id).Should().Be(before + 1);
    }

    /// <summary>
    /// Verifies a second batch reporting the same folder while its check is still running does not start another check.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task DeletionProgressed_FolderCheckStillRunning_DoesNotStartAnother()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var before = scenario.Dispatcher.Sent<SyncFolderCommand>().Count(c => c.FolderId == scenario.Sent.Id);
        var gate = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Dispatcher.OnAsync<SyncFolderCommand>((_, _) =>
        {
            started.TrySetResult();
            return gate.Task;
        });
        var batch = new DeletionProgressEventArgs(scenario.Account.Id, 1, 5, false, null, false, scenario.Sent.Id);

        scenario.SyncEvents.RaiseDeletion(batch);
        await Task.WhenAll(scenario.UiThread.Invocations);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        scenario.SyncEvents.RaiseDeletion(batch);
        await Task.WhenAll(scenario.UiThread.Invocations);
        var whileRunning = scenario.Dispatcher.Sent<SyncFolderCommand>().Count(c => c.FolderId == scenario.Sent.Id);
        gate.SetResult(null);
        await scenario.ViewModel.WhenIdleAsync();
        scenario.SyncEvents.RaiseDeletion(batch);
        await Task.WhenAll(scenario.UiThread.Invocations);
        await scenario.ViewModel.WhenIdleAsync();

        whileRunning.Should().Be(before + 1);
        scenario.Dispatcher.Sent<SyncFolderCommand>().Count(c => c.FolderId == scenario.Sent.Id).Should().Be(before + 2);
    }

    /// <summary>
    /// Verifies a change made outside the window reloads the list and the unread counts.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task RefreshAfterLocalChange_MessageRemoved_ReloadsListAndUnreadCounts()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var counts = scenario.Dispatcher.Sent<GetUnreadCountsQuery>().Count;
        scenario.Messages.RemoveAt(0);

        scenario.ViewModel.RefreshAfterLocalChange();
        await Task.WhenAll(scenario.UiThread.Invocations);
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.Messages.Should().ContainSingle();
        scenario.Dispatcher.Sent<GetUnreadCountsQuery>().Count.Should().BeGreaterThan(counts);
    }

    /// <summary>
    /// Verifies delete is unavailable without a selected message.
    /// </summary>
    [Fact]
    public async Task DeleteSelected_NoSelection_CannotExecute()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();

        scenario.ViewModel.DeleteSelectedCommand.CanExecute(null).Should().BeFalse();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
        scenario.ViewModel.DeleteSelectedCommand.CanExecute(null).Should().BeTrue();
    }

    /// <summary>
    /// Verifies the settings command opens the settings dialog.
    /// </summary>
    [Fact]
    public async Task OpenSettings_Executed_ShowsSettingsDialog()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();

        await scenario.ViewModel.OpenSettingsCommand.ExecuteAsync(null);

        scenario.Dialogs.SettingsCalls.Should().Be(1);
    }

    /// <summary>
    /// Verifies the manage-labels command opens the manager and reloads the label nodes afterwards.
    /// </summary>
    [Fact]
    public async Task ManageLabels_ManagerChangesLabels_ReloadsLabelNodes()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        scenario.Dialogs.OnLabelManager = () => scenario.Dispatcher.On<GetLabelsQuery>(_ =>
            (IReadOnlyList<Label>)new List<Label> { scenario.Work, Label.Create("Travel", "#1E88E5") });

        await scenario.ViewModel.ManageLabelsCommand.ExecuteAsync(null);

        scenario.Dialogs.LabelManagerCalls.Should().Be(1);
        scenario.ViewModel.LabelNodes.Select(n => n.Name).Should().Equal("Travel", "Work");
    }

    /// <summary>
    /// Verifies deleting the selected label in the manager leaves the label view and falls back to the unified inbox.
    /// </summary>
    [Fact]
    public async Task ManageLabels_SelectedLabelDeleted_FallsBackToUnifiedInbox()
    {
        var scenario = new Scenario();
        scenario.Messages[0].AddLabel(scenario.Work);
        await scenario.StartAsync();
        scenario.ViewModel.SelectedNode = scenario.ViewModel.LabelNodes.Single();
        await scenario.ViewModel.WhenIdleAsync();
        scenario.ViewModel.Messages.Should().ContainSingle();
        scenario.Dialogs.OnLabelManager = () => scenario.Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)new List<Label>());

        await scenario.ViewModel.ManageLabelsCommand.ExecuteAsync(null);
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.LabelNodes.Should().BeEmpty();
        scenario.ViewModel.SelectedNode.Should().BeSameAs(scenario.ViewModel.UnifiedInbox);
        scenario.ViewModel.Messages.Should().HaveCount(2);
    }

    /// <summary>
    /// Verifies the label choices list every label and mark the ones the selected message carries.
    /// </summary>
    [Fact]
    public async Task SelectedMessage_WithLabel_ShowsAssignedChoice()
    {
        var scenario = new Scenario();
        scenario.Messages[0].AddLabel(scenario.Work);
        await scenario.StartAsync();

        scenario.ViewModel.MessageLabelChoices.Should().BeEmpty();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages.Single(m => m.Id == scenario.Messages[0].Id);

        var choice = scenario.ViewModel.MessageLabelChoices.Should().ContainSingle().Which;
        choice.Name.Should().Be("Work");
        choice.IsAssigned.Should().BeTrue();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages.Single(m => m.Id == scenario.Messages[1].Id);
        scenario.ViewModel.MessageLabelChoices.Single().IsAssigned.Should().BeFalse();
    }

    /// <summary>
    /// Verifies ticking a label choice sends the set-label command and refreshes the chips.
    /// </summary>
    [Fact]
    public async Task ToggleMessageLabel_Assign_SendsSetMessageLabelCommandAndRefreshesChips()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];
        scenario.ViewModel.SelectedMessage = item;
        var choice = scenario.ViewModel.MessageLabelChoices.Single();
        choice.IsAssigned = true;

        await scenario.ViewModel.ToggleMessageLabelCommand.ExecuteAsync(choice);

        var sent = scenario.Dispatcher.Sent<SetMessageLabelCommand>().Should().ContainSingle().Which;
        sent.MessageId.Should().Be(item.Id);
        sent.LabelId.Should().Be(scenario.Work.Id);
        sent.Assigned.Should().BeTrue();
        item.Labels.Should().ContainSingle().Which.Name.Should().Be("Work");
        item.HasLabels.Should().BeTrue();
    }

    /// <summary>
    /// Verifies unticking a label choice removes the chip.
    /// </summary>
    [Fact]
    public async Task ToggleMessageLabel_Unassign_SendsCommandAndRemovesChip()
    {
        var scenario = new Scenario();
        scenario.Messages[0].AddLabel(scenario.Work);
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages.Single(m => m.Id == scenario.Messages[0].Id);
        scenario.ViewModel.SelectedMessage = item;
        var choice = scenario.ViewModel.MessageLabelChoices.Single();
        choice.IsAssigned = false;

        await scenario.ViewModel.ToggleMessageLabelCommand.ExecuteAsync(choice);

        scenario.Dispatcher.Sent<SetMessageLabelCommand>().Should().ContainSingle().Which.Assigned.Should().BeFalse();
        item.Labels.Should().BeEmpty();
        item.HasLabels.Should().BeFalse();
    }

    /// <summary>
    /// Verifies a failing toggle reverts the choice and reports the failure in the status line.
    /// </summary>
    [Fact]
    public async Task ToggleMessageLabel_Fails_RevertsChoiceAndReportsStatus()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<SetMessageLabelCommand>(_ => throw new InvalidOperationException("boom"));
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages[0];
        scenario.ViewModel.SelectedMessage = item;
        var choice = scenario.ViewModel.MessageLabelChoices.Single();
        choice.IsAssigned = true;

        await scenario.ViewModel.ToggleMessageLabelCommand.ExecuteAsync(choice);

        choice.IsAssigned.Should().BeFalse();
        item.Labels.Should().BeEmpty();
        scenario.ViewModel.StatusText.Should().Contain("boom").And.Contain(scenario.Localizer["Error_SetLabel"]);
    }

    /// <summary>
    /// Verifies removing the label of the selected label node drops the message from the list.
    /// </summary>
    [Fact]
    public async Task ToggleMessageLabel_UnassignInLabelView_RemovesMessageFromList()
    {
        var scenario = new Scenario();
        scenario.Messages[0].AddLabel(scenario.Work);
        await scenario.StartAsync();
        scenario.ViewModel.SelectedNode = scenario.ViewModel.LabelNodes.Single();
        await scenario.ViewModel.WhenIdleAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages.Single();
        var choice = scenario.ViewModel.MessageLabelChoices.Single();
        choice.IsAssigned = false;

        await scenario.ViewModel.ToggleMessageLabelCommand.ExecuteAsync(choice);

        scenario.ViewModel.Messages.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies a confirmed deletion sends the command, removes the account node and resets the list.
    /// </summary>
    [Fact]
    public async Task DeleteAccount_Confirmed_SendsCommandAndRemovesNodeAndResetsList()
    {
        var scenario = new Scenario();
        scenario.Dialogs.ConfirmResult = true;
        scenario.Dispatcher.On<DeleteAccountCommand>(_ =>
        {
            scenario.HasAccount = false;
            return Unit.Value;
        });
        await scenario.StartAsync();
        var node = scenario.ViewModel.Accounts.Single();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];

        await scenario.ViewModel.DeleteAccountCommand.ExecuteAsync(node);
        await scenario.ViewModel.WhenIdleAsync();

        scenario.Dispatcher.Sent<DeleteAccountCommand>().Should().ContainSingle().Which.AccountId.Should().Be(scenario.Account.Id);
        scenario.ViewModel.Accounts.Should().BeEmpty();
        scenario.ViewModel.TreeRoots.OfType<AccountNodeViewModel>().Should().BeEmpty();
        scenario.ViewModel.Messages.Should().BeEmpty();
        scenario.ViewModel.SelectedMessage.Should().BeNull();
        scenario.ViewModel.SelectedNode.Should().BeSameAs(scenario.ViewModel.UnifiedInbox);
        scenario.ViewModel.StatusText.Should().Contain(scenario.Account.EmailAddress);
    }

    /// <summary>
    /// Verifies cancelling the confirmation sends nothing.
    /// </summary>
    [Fact]
    public async Task DeleteAccount_Cancelled_SendsNothing()
    {
        var scenario = new Scenario();
        scenario.Dialogs.ConfirmResult = false;
        await scenario.StartAsync();

        await scenario.ViewModel.DeleteAccountCommand.ExecuteAsync(scenario.ViewModel.Accounts.Single());

        scenario.Dialogs.Confirmations.Should().ContainSingle();
        scenario.Dispatcher.Sent<DeleteAccountCommand>().Should().BeEmpty();
        scenario.ViewModel.Accounts.Should().ContainSingle();
    }

    /// <summary>
    /// Verifies the confirmation names the address and says the server mailbox is not touched.
    /// </summary>
    [Fact]
    public async Task DeleteAccount_ConfirmText_NamesAddressAndSaysServerUntouched()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();

        await scenario.ViewModel.DeleteAccountCommand.ExecuteAsync(scenario.ViewModel.Accounts.Single());

        var confirmation = scenario.Dialogs.Confirmations.Should().ContainSingle().Which;
        confirmation.Message.Should().Contain("me@example.com").And.Contain("服务器上的邮箱不受影响");
        confirmation.OkText.Should().Be("移除账号");
    }

    /// <summary>
    /// Verifies a failing deletion keeps the node and reports the error.
    /// </summary>
    [Fact]
    public async Task DeleteAccount_CommandFails_KeepsNodeAndShowsError()
    {
        var scenario = new Scenario();
        scenario.Dialogs.ConfirmResult = true;
        scenario.Dispatcher.On<DeleteAccountCommand>(_ => throw new IOException("locked"));
        await scenario.StartAsync();

        await scenario.ViewModel.DeleteAccountCommand.ExecuteAsync(scenario.ViewModel.Accounts.Single());

        scenario.ViewModel.Accounts.Should().ContainSingle();
        scenario.ViewModel.Messages.Should().NotBeEmpty();
        scenario.ViewModel.StatusText.Should().Contain("locked").And.Contain(scenario.Localizer["Error_DeleteAccount"]);
    }

    /// <summary>
    /// Verifies a deletion that fails after the rows are already gone still removes the node and shows the error.
    /// </summary>
    [Fact]
    public async Task DeleteAccount_CommandFailsAfterRowsGone_RemovesNodeAndShowsError()
    {
        var scenario = new Scenario();
        scenario.Dialogs.ConfirmResult = true;
        scenario.Dispatcher.On<DeleteAccountCommand>(_ =>
        {
            scenario.HasAccount = false;
            throw new IOException("keychain locked");
        });
        await scenario.StartAsync();

        await scenario.ViewModel.DeleteAccountCommand.ExecuteAsync(scenario.ViewModel.Accounts.Single());
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.Accounts.Should().BeEmpty();
        scenario.ViewModel.TreeRoots.OfType<AccountNodeViewModel>().Should().BeEmpty();
        scenario.ViewModel.Messages.Should().BeEmpty();
        scenario.ViewModel.StatusText.Should().Contain("keychain locked").And.Contain(scenario.Localizer["Error_DeleteAccount"]);
    }

    /// <summary>
    /// Verifies deleting another account while a search is active re-runs the search instead of showing the folder list.
    /// </summary>
    [Fact]
    public async Task DeleteAccount_SearchActive_RerunsSearchAndKeepsSearchText()
    {
        var scenario = new Scenario();
        var other = TestData.Account("other@example.com");
        var otherInbox = TestData.Folder(other, "INBOX", FolderRole.Inbox);
        var removed = false;
        scenario.Dialogs.ConfirmResult = true;
        scenario.Dispatcher.On<GetAccountsQuery>(_ => removed ? new List<MailAccount> { scenario.Account } : new List<MailAccount> { scenario.Account, other });
        scenario.Dispatcher.On<GetFoldersQuery>(q => q.AccountId == other.Id
            ? new List<MailFolder> { otherInbox }
            : q.AccountId == scenario.Account.Id ? new List<MailFolder> { scenario.Inbox } : []);
        scenario.Dispatcher.On<DeleteAccountCommand>(_ =>
        {
            removed = true;
            return Unit.Value;
        });
        await scenario.StartAsync();
        scenario.ViewModel.SearchText = "Hello 2";
        await scenario.ViewModel.SearchCommand.ExecuteAsync(null);

        await scenario.ViewModel.DeleteAccountCommand.ExecuteAsync(scenario.ViewModel.Accounts.Single(a => a.Account.Id == other.Id));
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.SearchText.Should().Be("Hello 2");
        scenario.Dispatcher.Sent<SearchMessagesQuery>().Should().HaveCount(2);
        scenario.ViewModel.Messages.Select(m => m.Subject).Should().Equal("Hello 2");
    }

    /// <summary>
    /// Verifies a reload that was already running cannot re-insert the node of an account a newer reload removed.
    /// </summary>
    [Fact]
    public async Task Refresh_StaleReloadSeesRemovedAccount_DoesNotReinsertNode()
    {
        var scenario = new Scenario();
        var other = TestData.Account("other@example.com");
        var otherInbox = TestData.Folder(other, "INBOX", FolderRole.Inbox);
        await scenario.StartAsync();
        var accounts = new List<MailAccount> { scenario.Account, other };
        var gate = new TaskCompletionSource();
        var gated = false;
        scenario.Dispatcher.On<GetAccountsQuery>(_ => accounts.ToList());
        scenario.Dispatcher.OnAsync<GetFoldersQuery>(async (q, _) =>
        {
            if (q.AccountId == scenario.Account.Id && !gated)
            {
                // Only the first (stale) reload parks here, after it has read the account list but before it reaches the other account.
                gated = true;
                await gate.Task;
            }

            return q.AccountId == other.Id
                ? new List<MailFolder> { otherInbox }
                : q.AccountId == scenario.Account.Id ? new List<MailFolder> { scenario.Inbox, scenario.Sent } : [];
        });
        var stale = scenario.ViewModel.RefreshAsync();
        accounts.Remove(other);

        await scenario.ViewModel.RefreshAsync();
        gate.SetResult();
        await stale;
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.Accounts.Select(a => a.Account.Id).Should().Equal(scenario.Account.Id);
        scenario.ViewModel.TreeRoots.OfType<AccountNodeViewModel>().Should().ContainSingle();
    }

    /// <summary>
    /// Verifies deleting one account leaves a selection in another account alone.
    /// </summary>
    [Fact]
    public async Task DeleteAccount_OtherAccountSelected_KeepsSelection()
    {
        var scenario = new Scenario();
        var other = TestData.Account("other@example.com");
        var otherInbox = TestData.Folder(other, "INBOX", FolderRole.Inbox);
        var removed = false;
        scenario.Dialogs.ConfirmResult = true;
        scenario.Dispatcher.On<GetAccountsQuery>(_ => removed ? new List<MailAccount> { other } : new List<MailAccount> { scenario.Account, other });
        scenario.Dispatcher.On<GetFoldersQuery>(q => q.AccountId == other.Id
            ? new List<MailFolder> { otherInbox }
            : q.AccountId == scenario.Account.Id ? new List<MailFolder> { scenario.Inbox } : []);
        scenario.Dispatcher.On<GetMessagesQuery>(_ => new List<MailMessage>());
        scenario.Dispatcher.On<DeleteAccountCommand>(_ =>
        {
            removed = true;
            return Unit.Value;
        });
        await scenario.StartAsync();
        var otherFolder = scenario.ViewModel.Accounts.Single(a => a.Account.Id == other.Id).Folders.Single();
        scenario.ViewModel.SelectedNode = otherFolder;
        await scenario.ViewModel.WhenIdleAsync();

        await scenario.ViewModel.DeleteAccountCommand.ExecuteAsync(scenario.ViewModel.Accounts.Single(a => a.Account.Id == scenario.Account.Id));
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.Accounts.Should().ContainSingle().Which.Account.Id.Should().Be(other.Id);
        scenario.ViewModel.SelectedNode.Should().BeSameAs(otherFolder);
    }

    /// <summary>
    /// Verifies deleting the account that owns the selected folder moves the selection to the unified inbox.
    /// </summary>
    [Fact]
    public async Task DeleteAccount_SelectedAccountRemoved_SelectsUnifiedInbox()
    {
        var scenario = new Scenario();
        var other = TestData.Account("other@example.com");
        var otherInbox = TestData.Folder(other, "INBOX", FolderRole.Inbox);
        var removed = false;
        scenario.Dialogs.ConfirmResult = true;
        scenario.Dispatcher.On<GetAccountsQuery>(_ => removed ? new List<MailAccount> { other } : new List<MailAccount> { scenario.Account, other });
        scenario.Dispatcher.On<GetFoldersQuery>(q => q.AccountId == other.Id
            ? new List<MailFolder> { otherInbox }
            : q.AccountId == scenario.Account.Id ? new List<MailFolder> { scenario.Inbox } : []);
        scenario.Dispatcher.On<DeleteAccountCommand>(_ =>
        {
            removed = true;
            return Unit.Value;
        });
        await scenario.StartInInboxAsync();

        await scenario.ViewModel.DeleteAccountCommand.ExecuteAsync(scenario.ViewModel.Accounts.First(a => a.Account.Id == scenario.Account.Id));
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.SelectedNode.Should().BeSameAs(scenario.ViewModel.UnifiedInbox);
    }

    /// <summary>
    /// Verifies re-sign-in sends the command, then synchronizes the account and reports success.
    /// </summary>
    [Fact]
    public async Task ReauthenticateAccount_Succeeds_SendsCommandThenSyncsAccount()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<ReauthenticateOAuthAccountCommand>(_ => Unit.Value);
        await scenario.StartAsync();
        var node = scenario.ViewModel.Accounts.Single();

        await scenario.ViewModel.ReauthenticateAccountCommand.ExecuteAsync(node);

        var relevant = scenario.Dispatcher.Sent<object>().Where(r => r is ReauthenticateOAuthAccountCommand or SyncAccountCommand).ToList();
        relevant.Should().Equal(new ReauthenticateOAuthAccountCommand(scenario.Account.Id), new SyncAccountCommand(scenario.Account.Id));
        scenario.ViewModel.IsBusy.Should().BeFalse();
        scenario.ViewModel.StatusText.Should().NotBeEmpty();
    }

    /// <summary>
    /// Verifies a failed re-sign-in, such as an email mismatch, is reported with its message and nothing is synchronized.
    /// </summary>
    [Fact]
    public async Task ReauthenticateAccount_Fails_ShowsError()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<ReauthenticateOAuthAccountCommand>(_ =>
            throw new InvalidOperationException("Signed in as x@y.com but the account is me@example.com."));
        await scenario.StartAsync();

        await scenario.ViewModel.ReauthenticateAccountCommand.ExecuteAsync(scenario.ViewModel.Accounts.Single());

        scenario.ViewModel.StatusText.Should().Contain("Signed in as x@y.com but the account is me@example.com.")
            .And.Contain(scenario.Localizer["Error_Reauthenticate"]);
        scenario.Dispatcher.Sent<SyncAccountCommand>().Should().BeEmpty();
        scenario.ViewModel.IsBusy.Should().BeFalse();
    }

    /// <summary>
    /// Verifies a sync failing with the re-authentication exception shows a dedicated hint naming the account.
    /// </summary>
    [Fact]
    public async Task Sync_ReauthenticationRequired_ShowsDedicatedStatusNamingAccount()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<SyncAccountCommand>(_ => throw new OAuthReauthenticationRequiredException(scenario.Account.EmailAddress));
        await scenario.StartAsync();

        await scenario.ViewModel.SyncCommand.ExecuteAsync(null);

        scenario.ViewModel.StatusText.Should().Contain(scenario.Account.EmailAddress).And.Contain("重新登录");
    }

    /// <summary>
    /// Verifies only OAuth accounts offer re-sign-in.
    /// </summary>
    [Fact]
    public void AccountNode_CanReauthenticate_OnlyForOAuthAccounts()
    {
        new AccountNodeViewModel(TestData.Account()).CanReauthenticate.Should().BeFalse();
        new AccountNodeViewModel(TestData.OAuthAccount()).CanReauthenticate.Should().BeTrue();
    }

    /// <summary>
    /// Background history progress is shown in the status line, and the final report replaces it.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task BackfillProgressed_RaisedOnBackgroundThread_ShowsCountInStatusLine()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();

        await Task.Run(() => scenario.SyncEvents.RaiseProgress(scenario.Account.Id, 250, finished: false), TestContext.Current.CancellationToken);
        await Task.WhenAll(scenario.UiThread.Invocations);
        var during = scenario.ViewModel.StatusText;
        await Task.Run(() => scenario.SyncEvents.RaiseProgress(scenario.Account.Id, 900, finished: true), TestContext.Current.CancellationToken);
        await Task.WhenAll(scenario.UiThread.Invocations);

        during.Should().Contain("250");
        scenario.ViewModel.StatusText.Should().Contain("900").And.NotBe(during);
    }

    /// <summary>
    /// When the UI thread cannot run one progress update, the next report is still shown.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task BackfillProgressed_UiThreadFailedOnce_NextReportIsShown()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        scenario.UiThread.FailuresRemaining = 1;

        scenario.SyncEvents.RaiseProgress(scenario.Account.Id, 10, finished: false);

        // The failed call is not awaited below: only the later, healthy update is under test.
        scenario.UiThread.Invocations.Clear();
        scenario.SyncEvents.RaiseProgress(scenario.Account.Id, 20, finished: false);
        await Task.WhenAll(scenario.UiThread.Invocations);

        scenario.ViewModel.StatusText.Should().Contain("20");
    }

    /// <summary>
    /// A progress report that names a folder shows the account, the folder, the count so far and how many older messages are left.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task BackfillProgressed_WithFolder_ShowsAccountFolderAndRemaining()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();

        await Task.Run(() => scenario.SyncEvents.RaiseProgress(scenario.Account.Id, 37, finished: false, "[Gmail]/Sent", 1234), TestContext.Current.CancellationToken);
        await Task.WhenAll(scenario.UiThread.Invocations);

        scenario.ViewModel.StatusText.Should()
            .Contain("37")
            .And.Contain(scenario.Account.EmailAddress)
            .And.Contain("[Gmail]/Sent")
            .And.Contain("1234");
    }

    /// <summary>
    /// After dispose a progress notification no longer touches the status line.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task BackfillProgressed_AfterDispose_DoesNothing()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var before = scenario.ViewModel.StatusText;

        scenario.ViewModel.Dispose();
        scenario.SyncEvents.RaiseProgress(scenario.Account.Id, 5, finished: false);

        scenario.ViewModel.StatusText.Should().Be(before);
        scenario.SyncEvents.HasSubscribers.Should().BeFalse();
    }

    /// <summary>
    /// Creates a scenario whose Inbox holds many messages and whose folder and search queries honour skip and take.
    /// </summary>
    /// <param name="count">The number of Inbox messages.</param>
    /// <returns>The scenario, not yet started.</returns>
    private static Scenario PagedScenario(int count)
    {
        var scenario = new Scenario();
        scenario.Messages.Clear();
        for (var i = 1; i <= count; i++)
        {
            scenario.Messages.Add(TestData.Message(scenario.Account, scenario.Inbox, (uint)i, $"Paged {i}"));
        }

        scenario.Dispatcher.On<GetMessagesQuery>(q => q.FolderId == scenario.Inbox.Id
            ? scenario.Messages.OrderByDescending(m => m.SentAt).Skip(q.Skip).Take(q.Take).ToList()
            : []);
        scenario.Dispatcher.On<GetUnifiedInboxQuery>(q => scenario.Messages.OrderByDescending(m => m.SentAt).Skip(q.Skip).Take(q.Take).ToList());
        scenario.Dispatcher.On<SearchMessagesQuery>(q => scenario.Messages
            .Where(m => m.Subject.Contains(q.Criteria.Text, StringComparison.Ordinal))
            .OrderByDescending(m => m.SentAt).Skip(q.Skip).Take(q.Take).ToList());
        return scenario;
    }

    /// <summary>
    /// Verifies scrolling past a full page appends the next pages until everything is listed, then stops asking.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task LoadMoreAsync_FullPages_AppendsUntilEverythingIsListed()
    {
        var scenario = PagedScenario(120);
        await scenario.StartInInboxAsync();
        scenario.ViewModel.Messages.Should().HaveCount(50);

        await scenario.ViewModel.LoadMoreAsync();
        scenario.ViewModel.Messages.Should().HaveCount(100);
        await scenario.ViewModel.LoadMoreAsync();
        scenario.ViewModel.Messages.Should().HaveCount(120);
        var queries = scenario.Dispatcher.Sent<GetMessagesQuery>().Count;
        await scenario.ViewModel.LoadMoreAsync();

        scenario.Dispatcher.Sent<GetMessagesQuery>().Should().HaveCount(queries);
        scenario.Dispatcher.Sent<GetMessagesQuery>().Select(q => q.Skip).Should().Equal(0, 50, 100);
        scenario.ViewModel.Messages.Select(m => m.Id).Should().OnlyHaveUniqueItems();
        scenario.ViewModel.Messages[^1].Subject.Should().Be("Paged 1");
    }

    /// <summary>
    /// Verifies a first page shorter than the page size never triggers another request.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task LoadMoreAsync_ShortFirstPage_SendsNoQuery()
    {
        var scenario = PagedScenario(5);
        await scenario.StartInInboxAsync();
        var queries = scenario.Dispatcher.Sent<GetMessagesQuery>().Count;

        await scenario.ViewModel.LoadMoreAsync();

        scenario.Dispatcher.Sent<GetMessagesQuery>().Should().HaveCount(queries);
        scenario.ViewModel.Messages.Should().HaveCount(5);
    }

    /// <summary>
    /// Verifies a refresh re-fetches every page loaded so far instead of cutting the list back to the first page.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task RefreshAsync_AfterLoadMore_KeepsLoadedPages()
    {
        var scenario = PagedScenario(120);
        await scenario.StartInInboxAsync();
        await scenario.ViewModel.LoadMoreAsync();

        await scenario.ViewModel.RefreshAsync();

        scenario.Dispatcher.Sent<GetMessagesQuery>().Last().Take.Should().Be(100);
        scenario.ViewModel.Messages.Should().HaveCount(100);
        await scenario.ViewModel.LoadMoreAsync();
        scenario.ViewModel.Messages.Should().HaveCount(120);
    }

    /// <summary>
    /// Verifies the next page of search results is requested with the search text and a skip.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task LoadMoreAsync_ShowingSearchResults_PagesTheSearch()
    {
        var scenario = PagedScenario(120);
        await scenario.StartInInboxAsync();
        scenario.ViewModel.SearchText = "Paged";
        await scenario.ViewModel.SearchCommand.ExecuteAsync(null);

        await scenario.ViewModel.LoadMoreAsync();

        var last = scenario.Dispatcher.Sent<SearchMessagesQuery>().Last();
        last.Criteria.Text.Should().Be("Paged");
        last.Skip.Should().Be(50);
        scenario.ViewModel.Messages.Should().HaveCount(100);
    }

    /// <summary>
    /// Verifies selecting another node starts again from the first page.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SelectedNode_ChangedAfterLoadMore_ReloadsFirstPageOnly()
    {
        var scenario = PagedScenario(120);
        await scenario.StartInInboxAsync();
        await scenario.ViewModel.LoadMoreAsync();

        scenario.ViewModel.SelectedNode = scenario.ViewModel.TreeRoots[0];
        await scenario.ViewModel.WhenIdleAsync();

        var query = scenario.Dispatcher.Sent<GetUnifiedInboxQuery>().Last();
        query.Skip.Should().Be(0);
        query.Take.Should().Be(50);
        scenario.ViewModel.Messages.Should().HaveCount(50);
    }

    /// <summary>
    /// Verifies a failed page load keeps the listed messages, reports the error and can be retried.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task LoadMoreAsync_QueryFails_KeepsListAndAllowsRetry()
    {
        var scenario = PagedScenario(120);
        await scenario.StartInInboxAsync();
        var fail = true;
        scenario.Dispatcher.On<GetMessagesQuery>(q => fail
            ? throw new InvalidOperationException("db locked")
            : scenario.Messages.OrderByDescending(m => m.SentAt).Skip(q.Skip).Take(q.Take).ToList());

        await scenario.ViewModel.LoadMoreAsync();

        scenario.ViewModel.Messages.Should().HaveCount(50);
        scenario.ViewModel.StatusText.Should().Contain("db locked");
        fail = false;
        await scenario.ViewModel.LoadMoreAsync();
        scenario.ViewModel.Messages.Should().HaveCount(100);
    }

    /// <summary>
    /// Verifies repeated scroll events while a page is loading send only one request.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task LoadMoreAsync_WhileLoading_SendsOnlyOneQuery()
    {
        var scenario = PagedScenario(120);
        await scenario.StartInInboxAsync();
        var gate = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Dispatcher.OnAsync<GetMessagesQuery>(async (q, _) =>
        {
            await gate.Task;
            return scenario.Messages.OrderByDescending(m => m.SentAt).Skip(q.Skip).Take(q.Take).ToList();
        });

        var first = scenario.ViewModel.LoadMoreAsync();
        var second = scenario.ViewModel.LoadMoreAsync();
        gate.SetResult(null);
        await Task.WhenAll(first, second);

        scenario.Dispatcher.Sent<GetMessagesQuery>().Count(q => q.Skip == 50).Should().Be(1);
        scenario.ViewModel.Messages.Should().HaveCount(100);
    }

    /// <summary>
    /// Verifies opening a folder checks it against the server at once.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SelectedNode_Folder_SynchronizesThatFolder()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();

        await SelectAsync(scenario, scenario.Sent);

        scenario.Dispatcher.Sent<SyncFolderCommand>().Should().ContainSingle(c => c.FolderId == scenario.Sent.Id)
            .Which.AccountId.Should().Be(scenario.Account.Id);
    }

    /// <summary>
    /// Verifies reopening a folder does not log in to the server again until a while has passed.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SelectedNode_FolderReopened_ChecksAgainOnlyAfterTheInterval()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        await SelectAsync(scenario, scenario.Sent);
        await SelectAsync(scenario, scenario.Inbox);
        scenario.Clock.Advance(TimeSpan.FromSeconds(29));
        await SelectAsync(scenario, scenario.Sent);
        var withinInterval = scenario.Dispatcher.Sent<SyncFolderCommand>().Count(c => c.FolderId == scenario.Sent.Id);

        await SelectAsync(scenario, scenario.Inbox);
        scenario.Clock.Advance(TimeSpan.FromSeconds(1));
        await SelectAsync(scenario, scenario.Sent);

        withinInterval.Should().Be(1);
        scenario.Dispatcher.Sent<SyncFolderCommand>().Count(c => c.FolderId == scenario.Sent.Id).Should().Be(2);
    }

    /// <summary>
    /// Verifies views spanning several folders are left to the regular synchronization.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SelectedNode_UnifiedInboxOrLabel_SynchronizesNoFolder()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var before = scenario.Dispatcher.Sent<SyncFolderCommand>().Count;

        scenario.ViewModel.SelectedNode = scenario.ViewModel.TreeRoots[0];
        await scenario.ViewModel.WhenIdleAsync();
        scenario.ViewModel.SelectedNode = scenario.ViewModel.LabelNodes.Single();
        await scenario.ViewModel.WhenIdleAsync();

        scenario.Dispatcher.Sent<SyncFolderCommand>().Should().HaveCount(before);
    }

    /// <summary>
    /// Verifies an unreachable server leaves the cached messages listed and is only logged.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SelectedNode_FolderCheckFails_KeepsCachedListAndLogsWarning()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        await SelectAsync(scenario, scenario.Sent);
        scenario.Clock.Advance(TimeSpan.FromMinutes(1));
        scenario.Dispatcher.On<SyncFolderCommand>(_ => throw new IOException("offline"));
        var status = scenario.ViewModel.StatusText;

        await SelectAsync(scenario, scenario.Inbox);

        scenario.ViewModel.Messages.Should().HaveCount(2);
        scenario.ViewModel.StatusText.Should().Be(status);
        scenario.Logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning);
    }

    /// <summary>
    /// Verifies a sent message synchronizes the Sent folder at once, even right after it was checked.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task MessageSent_FolderCheckedAMomentAgo_SynchronizesSentFolderAgain()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        await SelectAsync(scenario, scenario.Sent);

        await Task.Run(() => scenario.SyncEvents.RaiseSent(scenario.Account.Id), TestContext.Current.CancellationToken);
        await Task.WhenAll(scenario.UiThread.Invocations);
        await scenario.ViewModel.WhenIdleAsync();

        var checks = scenario.Dispatcher.Sent<SyncFolderCommand>().Where(c => c.FolderId == scenario.Sent.Id).ToList();
        checks.Should().HaveCount(2);
        checks.Should().OnlyContain(c => c.AccountId == scenario.Account.Id);
    }

    /// <summary>
    /// Verifies nothing is synchronized when the sending account has no cached Sent folder.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task MessageSent_NoSentFolder_SynchronizesNothing()
    {
        var scenario = new Scenario();
        scenario.Dispatcher.On<GetFoldersQuery>(_ => new List<MailFolder> { scenario.Inbox });
        await scenario.StartAsync();
        var before = scenario.Dispatcher.Sent<SyncFolderCommand>().Count;

        scenario.SyncEvents.RaiseSent(scenario.Account.Id);
        await Task.WhenAll(scenario.UiThread.Invocations);
        await scenario.ViewModel.WhenIdleAsync();

        scenario.Dispatcher.Sent<SyncFolderCommand>().Should().HaveCount(before);
    }

    /// <summary>
    /// After dispose a sent notification no longer synchronizes anything.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task MessageSent_AfterDispose_DoesNothing()
    {
        var scenario = new Scenario();
        await scenario.StartAsync();
        var before = scenario.Dispatcher.Sent<SyncFolderCommand>().Count;

        scenario.ViewModel.Dispose();
        scenario.SyncEvents.RaiseSent(scenario.Account.Id);
        await scenario.ViewModel.WhenIdleAsync();

        scenario.SyncEvents.HasSubscribers.Should().BeFalse();
        scenario.Dispatcher.Sent<SyncFolderCommand>().Should().HaveCount(before);
    }

    /// <summary>
    /// Selects the tree node of a folder and waits until the view model is idle.
    /// </summary>
    /// <param name="scenario">The scenario.</param>
    /// <param name="folder">The folder to open.</param>
    /// <returns>A task that completes when the list is loaded and the folder is checked.</returns>
    private static async Task SelectAsync(Scenario scenario, MailFolder folder)
    {
        scenario.ViewModel.SelectedNode = scenario.ViewModel.Accounts[0].Folders.Single(f => f.Folder.Id == folder.Id);
        await scenario.ViewModel.WhenIdleAsync();
    }
}
