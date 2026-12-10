using AwesomeAssertions;
using Swiftlet.Application.Labels;
using Swiftlet.Application.Queries;
using Swiftlet.Desktop.ViewModels.Main;
using Swiftlet.Domain.Labels;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests for the unread counts of the label tree and the overview page of the "Labels" node.
/// </summary>
public class LabelsPageTests
{
    /// <summary>
    /// Creates a scenario with the labels Work, Work/A and Work/B; the first message carries Work and Work/A, the second
    /// Work/B, and the first is unread.
    /// </summary>
    /// <returns>The scenario, and the label nodes by path.</returns>
    private static (MainWindowViewModelTests.Scenario Scenario, Label Root, Label A, Label B) CreateScenario()
    {
        var scenario = new MainWindowViewModelTests.Scenario();
        var root = Label.Create("Work", "#E53935");
        var a = Label.Create("Work/A", "#1E88E5");
        var b = Label.Create("Work/B", "#43A047");
        scenario.Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)new List<Label> { root, a, b });
        scenario.Messages[0].AddLabel(root);
        scenario.Messages[0].AddLabel(a);
        scenario.Messages[1].AddLabel(b);
        scenario.Messages[1].SetRead(true);
        return (scenario, root, a, b);
    }

    /// <summary>
    /// Finds a node of the label tree by its path.
    /// </summary>
    /// <param name="scenario">The scenario.</param>
    /// <param name="path">The path.</param>
    /// <returns>The node.</returns>
    private static LabelTreeNode Node(MainWindowViewModelTests.Scenario scenario, string path)
    {
        var stack = new Stack<LabelTreeNode>([scenario.ViewModel.LabelSection!]);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node.Path == path)
            {
                return node;
            }

            foreach (var child in node.Children)
            {
                stack.Push(child);
            }
        }

        throw new InvalidOperationException($"No node {path}.");
    }

    /// <summary>
    /// A label shows how many of its messages are unread, and a label without unread mail shows none.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task Start_LabelsWithMessages_ShowUnreadCountsOnTheNodes()
    {
        var (scenario, _, _, _) = CreateScenario();

        await scenario.StartAsync();

        Node(scenario, "Work/A").UnreadCount.Should().Be(1);
        Node(scenario, "Work/A").HasUnread.Should().BeTrue();
        Node(scenario, "Work/B").UnreadCount.Should().Be(0);
        Node(scenario, "Work/B").HasUnread.Should().BeFalse();
        Node(scenario, "Work/B").TotalCount.Should().Be(1);
    }

    /// <summary>
    /// A message carrying several labels counts once in a label that has sub-labels and once in the section.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task Start_MessageWithSeveralLabels_IsCountedOnceInParentAndSection()
    {
        var (scenario, _, _, _) = CreateScenario();

        await scenario.StartAsync();

        Node(scenario, "Work").TotalCount.Should().Be(2, "the first message carries Work and Work/A");
        Node(scenario, "Work").UnreadCount.Should().Be(1);
        scenario.ViewModel.LabelSection!.TotalCount.Should().Be(2);
        scenario.ViewModel.LabelSection.UnreadCount.Should().Be(1);
    }

    /// <summary>
    /// Reading a message updates the counts of its labels.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ReadMessage_UpdatesTheLabelCounts()
    {
        var (scenario, _, _, _) = CreateScenario();
        await scenario.StartAsync();

        scenario.Messages[0].SetRead(true);
        scenario.ViewModel.LabelSection!.UnreadCount.Should().Be(1, "nothing asked for new counts yet");
        await scenario.ViewModel.RefreshAsync();
        await scenario.ViewModel.WhenIdleAsync();

        Node(scenario, "Work/A").UnreadCount.Should().Be(0);
        scenario.ViewModel.LabelSection.UnreadCount.Should().Be(0);
    }

    /// <summary>
    /// Ticking a label in the "Labels" submenu updates the counts at once, and unticking it takes them back.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ApplyLabelToSelection_UnreadMessage_UpdatesTheLabelCounts()
    {
        var scenario = new MainWindowViewModelTests.Scenario();
        await scenario.StartAsync();
        var unread = scenario.ViewModel.Messages.First();
        scenario.ViewModel.SelectedMessages.Add(unread);
        scenario.ViewModel.RefreshLabelTargets();
        Node(scenario, "Work").UnreadCount.Should().Be(0);

        await scenario.ViewModel.ApplyLabelToSelectionCommand.ExecuteAsync(scenario.ViewModel.LabelTargets[0]);
        await scenario.ViewModel.WhenIdleAsync();

        Node(scenario, "Work").UnreadCount.Should().Be(1);

        scenario.ViewModel.RefreshLabelTargets();
        await scenario.ViewModel.ApplyLabelToSelectionCommand.ExecuteAsync(scenario.ViewModel.LabelTargets[0]);
        await scenario.ViewModel.WhenIdleAsync();

        Node(scenario, "Work").UnreadCount.Should().Be(0);
    }

    /// <summary>
    /// Ticking a label of the selected message updates the counts at once.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ToggleMessageLabel_UnreadMessage_UpdatesTheLabelCounts()
    {
        var scenario = new MainWindowViewModelTests.Scenario();
        await scenario.StartAsync();
        scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages.First();
        await scenario.ViewModel.WhenIdleAsync();

        // Selecting marks the message read; it is made unread again so that the unread count can be observed.
        scenario.ViewModel.SelectedMessage.Message.SetRead(false);
        var choice = scenario.ViewModel.MessageLabelChoices.Single();
        choice.IsAssigned = true;
        await scenario.ViewModel.ToggleMessageLabelCommand.ExecuteAsync(choice);
        await scenario.ViewModel.WhenIdleAsync();

        Node(scenario, "Work").UnreadCount.Should().Be(1);
    }

    /// <summary>
    /// Labels applied by the classify dialog are counted although the label tree itself did not change.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task ClassifySelected_ExistingLabelApplied_UpdatesTheLabelCounts()
    {
        var scenario = new MainWindowViewModelTests.Scenario(withAi: true);
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages.First();
        scenario.ViewModel.SelectedMessage = item;
        await scenario.ViewModel.WhenIdleAsync();
        scenario.Dialogs.OnClassify = () =>
        {
            scenario.Messages.Single(m => m.Id == item.Id).AddLabel(scenario.Work);
            return true;
        };
        Node(scenario, "Work").TotalCount.Should().Be(0);

        await scenario.ViewModel.ClassifySelectedCommand.ExecuteAsync(null);
        await scenario.ViewModel.WhenIdleAsync();

        Node(scenario, "Work").TotalCount.Should().Be(1);
    }

    /// <summary>
    /// Selecting the "Labels" node shows the overview page in place of the list, and another node takes it away.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task SelectSection_ShowsLabelsPage_AndAnotherNodeHidesIt()
    {
        var (scenario, _, _, _) = CreateScenario();
        await scenario.StartAsync();

        scenario.ViewModel.SelectedNode = scenario.ViewModel.LabelSection;
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.IsLabelsPageShown.Should().BeTrue();
        scenario.ViewModel.IsInfoPageShown.Should().BeTrue();
        scenario.ViewModel.IsAccountPageShown.Should().BeFalse();
        scenario.ViewModel.Messages.Should().BeEmpty();

        scenario.ViewModel.SelectedNode = scenario.ViewModel.UnifiedInbox;
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.IsLabelsPageShown.Should().BeFalse();
        scenario.ViewModel.IsInfoPageShown.Should().BeFalse();
    }

    /// <summary>
    /// The page shows the totals and one row per label with its counts, indented by level.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task LabelsPage_ListsEveryLabelWithCounts()
    {
        var (scenario, _, _, _) = CreateScenario();
        scenario.Localizer.SetPreference("en");
        await scenario.StartAsync();
        scenario.ViewModel.SelectedNode = scenario.ViewModel.LabelSection;
        await scenario.ViewModel.WhenIdleAsync();

        var page = scenario.ViewModel.LabelsPage!;

        page.LabelCountText.Should().Be("3");
        page.MessageCountText.Should().Be("2");
        page.UnreadCountText.Should().Be("1");
        page.HasLabels.Should().BeTrue();
        page.Rows.Select(r => (r.Node.Path, r.Levels, r.Total, r.Unread, r.HasUnread)).Should().Equal(
            ("Work", 0, "2", "1", true),
            ("Work/A", 1, "1", "1", true),
            ("Work/B", 1, "1", "0", false));
        page.Rows[1].Indent.Left.Should().BeGreaterThan(page.Rows[0].Indent.Left);
        page.Rows[0].CountsTip.Should().Be("1 unread, 2 total messages");
        page.Rows[2].CountsTip.Should().Be("0 unread, 1 total messages");
        page.Rows[0].AutomationName.Should().Be("Work, 1 unread, 2 total messages");
    }

    /// <summary>
    /// Without labels the page says so and lists nothing.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task LabelsPage_NoLabels_IsEmpty()
    {
        var scenario = new MainWindowViewModelTests.Scenario();
        scenario.Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)new List<Label>());
        await scenario.StartAsync();
        scenario.ViewModel.SelectedNode = scenario.ViewModel.LabelSection;
        await scenario.ViewModel.WhenIdleAsync();

        var page = scenario.ViewModel.LabelsPage!;

        page.IsEmpty.Should().BeTrue();
        page.HasLabels.Should().BeFalse();
        page.Rows.Should().BeEmpty();
        page.LabelCountText.Should().Be("0");
    }

    /// <summary>
    /// Choosing a row of the page selects that label, which lists its messages.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task LabelsPage_SelectRow_SelectsTheLabelNode()
    {
        var (scenario, _, _, _) = CreateScenario();
        await scenario.StartAsync();
        scenario.ViewModel.SelectedNode = scenario.ViewModel.LabelSection;
        await scenario.ViewModel.WhenIdleAsync();
        var row = scenario.ViewModel.LabelsPage!.Rows.Single(r => r.Node.Path == "Work/B");

        scenario.ViewModel.LabelsPage.SelectCommand.Execute(row.Node);
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.SelectedNode.Should().BeSameAs(row.Node);
        scenario.ViewModel.IsLabelsPageShown.Should().BeFalse();
    }

    /// <summary>
    /// Choosing a row while the "Labels" section and the label's group are folded unfolds them, so the label is visible.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task LabelsPage_SelectRowInFoldedTree_ExpandsAncestors()
    {
        var (scenario, _, _, _) = CreateScenario();
        await scenario.StartAsync();
        scenario.ViewModel.SelectedNode = scenario.ViewModel.LabelSection;
        await scenario.ViewModel.WhenIdleAsync();
        var page = scenario.ViewModel.LabelsPage!;
        var row = page.Rows.Single(r => r.Node.Path == "Work/B");
        var section = scenario.ViewModel.LabelSection!;
        var group = section.Children.Single(c => c.Path == "Work");
        section.IsExpanded = false;
        group.IsExpanded = false;

        page.SelectCommand.Execute(row.Node);
        await scenario.ViewModel.WhenIdleAsync();

        section.IsExpanded.Should().BeTrue();
        group.IsExpanded.Should().BeTrue();
        scenario.ViewModel.SelectedNode.Should().BeSameAs(row.Node);
    }

    /// <summary>
    /// When the labels change while the overview is shown, the page stays and follows the new tree.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task LabelsReloaded_WhilePageShown_KeepsThePage()
    {
        var (scenario, _, _, _) = CreateScenario();
        var stored = new List<Label> { Label.Create("Work", "#E53935") };
        scenario.Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)stored.ToList());
        await scenario.StartAsync();
        scenario.ViewModel.SelectedNode = scenario.ViewModel.LabelSection;
        await scenario.ViewModel.WhenIdleAsync();

        stored.Add(Label.Create("Travel", "#1E88E5"));
        await scenario.ViewModel.RefreshAsync();
        await scenario.ViewModel.WhenIdleAsync();

        scenario.ViewModel.SelectedNode.Should().BeSameAs(scenario.ViewModel.LabelSection);
        scenario.ViewModel.LabelsPage.Should().NotBeNull();
        scenario.ViewModel.LabelsPage.Section.Should().BeSameAs(scenario.ViewModel.LabelSection);
        scenario.ViewModel.LabelsPage.LabelCountText.Should().Be("2");
    }
}
