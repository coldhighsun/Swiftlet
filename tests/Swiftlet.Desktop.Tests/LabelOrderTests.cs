using AwesomeAssertions;
using Mediator;
using Swiftlet.Application.Labels;
using Swiftlet.Application.Queries;
using Swiftlet.Desktop.ViewModels.Main;
using Swiftlet.Domain.Folders;
using Swiftlet.Domain.Labels;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests for moving label nodes in the sidebar tree and the order of the label chips of a message.
/// </summary>
public class LabelOrderTests
{
    /// <summary>
    /// Creates a scenario with the labels Alpha, Beta and Gamma at the top level, in that order.
    /// </summary>
    /// <param name="labels">The labels the fake database returns.</param>
    /// <returns>The scenario.</returns>
    private static MainWindowViewModelTests.Scenario CreateScenario(out List<Label> labels)
    {
        var scenario = new MainWindowViewModelTests.Scenario();
        var stored = new List<Label>
        {
            Label.Create("Alpha", "#E53935"),
            Label.Create("Beta", "#1E88E5"),
            Label.Create("Gamma", "#43A047"),
        };
        for (var i = 0; i < stored.Count; i++)
        {
            stored[i].MoveTo(i);
        }

        labels = stored;
        scenario.Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)stored.Select(CopyOf).ToList());
        scenario.Dispatcher.On<ReorderLabelsCommand>(_ => Unit.Value);
        return scenario;
    }

    /// <summary>
    /// Makes a copy of a label as another read from the database would be.
    /// </summary>
    /// <param name="label">The label.</param>
    /// <returns>The copy, with the same identifier and position.</returns>
    private static Label CopyOf(Label label)
    {
        var copy = Label.Create(label.Name, label.Color);

        // The identifier has no public setter; a row read from the database carries the stored one.
        typeof(Label).GetProperty(nameof(Label.Id))!.SetValue(copy, label.Id);
        copy.MoveTo(label.SortOrder);
        return copy;
    }

    /// <summary>
    /// Verifies moving a label reorders the tree, keeps the selection and sends the order of every label.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task MoveLabelAsync_ToNewIndex_ReordersTreeAndSendsOrder()
    {
        var scenario = CreateScenario(out _);
        await scenario.StartAsync();
        var nodes = scenario.ViewModel.LabelNodes.ToList();
        var alpha = nodes[0];
        var selected = scenario.ViewModel.SelectedNode;

        await scenario.ViewModel.MoveLabelAsync(alpha, 2);

        scenario.ViewModel.LabelNodes.Select(n => n.Name).Should().Equal("Beta", "Gamma", "Alpha");
        scenario.ViewModel.SelectedNode.Should().BeSameAs(selected);
        var sent = scenario.Dispatcher.Sent<ReorderLabelsCommand>().Should().ContainSingle().Which;
        sent.LabelIds.Should().Equal(scenario.ViewModel.LabelNodes.Select(n => n.Label.Id));
        scenario.ViewModel.LabelNodes.Select(n => n.Label.SortOrder).Should().Equal(0, 1, 2);
    }

    /// <summary>
    /// Verifies a move to the current position changes nothing and sends nothing.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task MoveLabelAsync_SamePosition_SendsNothing()
    {
        var scenario = CreateScenario(out _);
        await scenario.StartAsync();
        var beta = scenario.ViewModel.LabelNodes.ElementAt(1);

        await scenario.ViewModel.MoveLabelAsync(beta, 1);

        scenario.ViewModel.LabelNodes.Select(n => n.Name).Should().Equal("Alpha", "Beta", "Gamma");
        scenario.Dispatcher.Sent<ReorderLabelsCommand>().Should().BeEmpty();
    }

    /// <summary>
    /// Verifies a label moves only among its own level and takes its children along.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task MoveLabelAsync_NestedLabels_KeepsHierarchy()
    {
        var scenario = new MainWindowViewModelTests.Scenario();
        var stored = new List<Label>
        {
            Label.Create("Work", "#E53935"),
            Label.Create("Work/A", "#1E88E5"),
            Label.Create("Work/B", "#43A047"),
            Label.Create("Home", "#FB8C00"),
        };
        for (var i = 0; i < stored.Count; i++)
        {
            stored[i].MoveTo(i);
        }

        scenario.Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)stored.Select(CopyOf).ToList());
        scenario.Dispatcher.On<ReorderLabelsCommand>(_ => Unit.Value);
        await scenario.StartAsync();
        var b = scenario.ViewModel.LabelNodes.Single(n => n.Name == "Work/B");

        await scenario.ViewModel.MoveLabelAsync(b, 0);

        scenario.ViewModel.LabelNodes.Select(n => n.Name).Should().Equal("Work", "Work/B", "Work/A", "Home");
        scenario.ViewModel.GetLabelSiblings(b)!.Select(n => n.DisplayName).Should().Equal("B", "A");
    }

    /// <summary>
    /// Verifies a group moves among its siblings with everything below it and the whole tree is renumbered.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task MoveLabelAsync_Group_MovesSubtreeAndSendsOrder()
    {
        var scenario = new MainWindowViewModelTests.Scenario();
        var stored = new List<Label>
        {
            Label.Create("Work/A", "#1E88E5"),
            Label.Create("Work/B", "#43A047"),
            Label.Create("Home", "#FB8C00"),
        };
        for (var i = 0; i < stored.Count; i++)
        {
            stored[i].MoveTo(i);
        }

        scenario.Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)stored.Select(CopyOf).ToList());
        scenario.Dispatcher.On<ReorderLabelsCommand>(_ => Unit.Value);
        await scenario.StartAsync();
        var home = scenario.ViewModel.LabelNodes.Single(n => n.Name == "Home");
        var group = scenario.ViewModel.GetLabelSiblings(home)!.OfType<LabelGroupNodeViewModel>().Single();

        await scenario.ViewModel.MoveLabelAsync(group, 1);

        scenario.ViewModel.LabelNodes.Select(n => n.Name).Should().Equal("Home", "Work/A", "Work/B");
        var sent = scenario.Dispatcher.Sent<ReorderLabelsCommand>().Should().ContainSingle().Which;
        sent.LabelIds.Should().Equal(scenario.ViewModel.LabelNodes.Select(n => n.Label.Id));
    }

    /// <summary>
    /// Verifies a failed save restores the stored order and shows an error.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task MoveLabelAsync_SaveFails_RestoresStoredOrderAndShowsError()
    {
        var scenario = CreateScenario(out _);
        scenario.Dispatcher.On<ReorderLabelsCommand>(_ => throw new InvalidOperationException("disk full"));
        await scenario.StartAsync();
        var alpha = scenario.ViewModel.LabelNodes.First();

        await scenario.ViewModel.MoveLabelAsync(alpha, 2);

        scenario.ViewModel.LabelNodes.Select(n => n.Name).Should().Equal("Alpha", "Beta", "Gamma");
        scenario.ViewModel.StatusText.Should().Contain(scenario.Localizer["Error_ReorderLabels"]);
    }

    /// <summary>
    /// Verifies the chips of a message follow the saved order of the labels, not the name.
    /// </summary>
    [Fact]
    public void Labels_Chips_FollowSavedOrder()
    {
        var account = TestData.Account();
        var message = TestData.Message(account, TestData.Folder(account, "INBOX", FolderRole.Inbox), 1);
        var first = Label.Create("Zeta", "#E53935");
        first.MoveTo(0);
        var second = Label.Create("Alpha", "#1E88E5");
        second.MoveTo(1);
        message.AddLabel(second);
        message.AddLabel(first);

        var item = new MessageItemViewModel(message, _ => Task.CompletedTask, _ => Task.CompletedTask, TestLocalizer.Chinese());

        item.Labels.Select(c => c.Name).Should().Equal("Zeta", "Alpha");
    }

    /// <summary>
    /// Verifies refreshing the chips of a message whose labels did not change raises no change notification.
    /// </summary>
    [Fact]
    public void RefreshLabels_SameLabels_RaisesNoChange()
    {
        var account = TestData.Account();
        var message = TestData.Message(account, TestData.Folder(account, "INBOX", FolderRole.Inbox), 1);
        message.AddLabel(Label.Create("Work", "#E53935"));
        var item = new MessageItemViewModel(message, _ => Task.CompletedTask, _ => Task.CompletedTask, TestLocalizer.English());
        var changes = new List<string?>();
        item.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        item.RefreshLabels();
        message.AddLabel(Label.Create("Home", "#1E88E5"));
        item.RefreshLabels();

        changes.Should().Equal(nameof(MessageItemViewModel.Labels), nameof(MessageItemViewModel.HasLabels));
        item.Labels.Select(c => c.Name).Should().BeEquivalentTo("Work", "Home");
    }

    /// <summary>
    /// Verifies a refresh that runs while the new order is being saved does not put the old order back on screen.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task MoveLabelAsync_RefreshDuringSave_KeepsNewOrder()
    {
        var scenario = CreateScenario(out var stored);
        await scenario.StartAsync();
        scenario.Dispatcher.OnAsync<ReorderLabelsCommand>(async (command, _) =>
        {
            // The refresh reads the old order, because nothing is stored yet.
            await scenario.ViewModel.RefreshAsync();
            foreach (var label in stored)
            {
                label.MoveTo(command.LabelIds.ToList().IndexOf(label.Id));
            }

            return Unit.Value;
        });
        var alpha = scenario.ViewModel.LabelNodes.First();

        await scenario.ViewModel.MoveLabelAsync(alpha, 2);

        scenario.ViewModel.LabelNodes.Select(n => n.Name).Should().Equal("Beta", "Gamma", "Alpha");
    }

    /// <summary>
    /// Verifies the chips of a listed message follow a new label order at once.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task MoveLabelAsync_ListedMessage_RedrawsChipsInNewOrder()
    {
        var scenario = CreateScenario(out var stored);
        var alphaCopy = CopyOf(stored[0]);
        var betaCopy = CopyOf(stored[1]);
        scenario.Messages[0].AddLabel(alphaCopy);
        scenario.Messages[0].AddLabel(betaCopy);
        await scenario.StartAsync();
        var item = scenario.ViewModel.Messages.Single(m => m.Id == scenario.Messages[0].Id);
        item.Labels.Select(c => c.Name).Should().Equal("Alpha", "Beta");

        await scenario.ViewModel.MoveLabelAsync(scenario.ViewModel.LabelNodes.First(), 1);

        item.Labels.Select(c => c.Name).Should().Equal("Beta", "Alpha");
    }
}
