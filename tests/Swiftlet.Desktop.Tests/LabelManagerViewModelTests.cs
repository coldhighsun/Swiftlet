using AwesomeAssertions;
using Mediator;
using Swiftlet.Application.Labels;
using Swiftlet.Desktop.ViewModels;
using Swiftlet.Desktop.ViewModels.Main;
using Swiftlet.Domain.Labels;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests for <see cref="LabelManagerViewModel"/>.
/// </summary>
public class LabelManagerViewModelTests
{
    /// <summary>
    /// A view model wired to a fake dispatcher backed by an in-memory label list.
    /// </summary>
    private sealed class Fixture
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="Fixture"/> class.
        /// </summary>
        public Fixture()
        {
            Dispatcher.On<GetLabelsQuery>(_ => (IReadOnlyList<Label>)Stored.OrderBy(l => l.SortOrder).ThenBy(l => l.Name, StringComparer.Ordinal).Select(CopyOf).ToList());
            Dispatcher.On<ReorderLabelsCommand>(c =>
            {
                for (var i = 0; i < c.LabelIds.Count; i++)
                {
                    Stored.Single(l => l.Id == c.LabelIds[i]).MoveTo(i);
                }

                return Unit.Value;
            });
            Dispatcher.On<CreateLabelCommand>(c => CreateStored(c));
            Dispatcher.On<UpdateLabelCommand>(_ => Unit.Value);
            Dispatcher.On<DeleteLabelCommand>(c =>
            {
                Stored.RemoveAll(l => l.Id == c.LabelId);
                return Unit.Value;
            });
            Dispatcher.On<RenameLabelGroupCommand>(_ => 0);
            Dispatcher.On<DeleteLabelGroupCommand>(_ => 0);
            ViewModel = new LabelManagerViewModel(Dispatcher, Dialogs, TestLocalizer.Chinese());
        }

        /// <summary>
        /// Gets the dispatcher.
        /// </summary>
        public FakeDispatcher Dispatcher { get; } = new();

        /// <summary>
        /// Gets the dialog service.
        /// </summary>
        public FakeDialogService Dialogs { get; } = new();

        /// <summary>
        /// Gets the labels the fake database holds.
        /// </summary>
        public List<Label> Stored { get; } = [];

        /// <summary>
        /// Gets the view model under test.
        /// </summary>
        public LabelManagerViewModel ViewModel { get; }

        /// <summary>
        /// Makes a copy of a label as another read from the database would be, so the view model never shares objects with the fake database.
        /// </summary>
        /// <param name="label">The stored label.</param>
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
        /// Stores the label a create command describes.
        /// </summary>
        /// <param name="command">The command.</param>
        /// <returns>The new label identifier.</returns>
        public Guid CreateStored(CreateLabelCommand command)
        {
            var label = Label.Create(command.Name, command.Color);
            Stored.Add(label);
            return label.Id;
        }
    }

    /// <summary>
    /// Verifies initialization lists the stored labels.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_StoredLabels_ListsThem()
    {
        var fixture = new Fixture();
        fixture.Stored.Add(Label.Create("Work", "#E53935"));

        await fixture.ViewModel.InitializeAsync();

        fixture.ViewModel.Nodes.Should().ContainSingle().Which.Should().BeOfType<LabelNodeViewModel>().Which.Name.Should().Be("Work");
        fixture.ViewModel.HasLabels.Should().BeTrue();
        fixture.ViewModel.ColorOptions.Should().HaveCountGreaterThanOrEqualTo(8).And.OnlyContain(c => c.Length == 7 && c[0] == '#');
    }

    /// <summary>
    /// Verifies adding a label sends the create command, reloads the list and clears the input.
    /// </summary>
    [Fact]
    public async Task Add_ValidName_SendsCreateAndReloads()
    {
        var fixture = new Fixture();
        await fixture.ViewModel.InitializeAsync();
        fixture.ViewModel.NewName = "Travel";
        fixture.ViewModel.NewColor = fixture.ViewModel.ColorOptions[1];

        await fixture.ViewModel.AddCommand.ExecuteAsync(null);

        var created = fixture.Dispatcher.Sent<CreateLabelCommand>().Should().ContainSingle().Which;
        created.Name.Should().Be("Travel");
        created.Color.Should().Be(fixture.ViewModel.ColorOptions[1]);
        fixture.ViewModel.Nodes.Select(n => n.DisplayName).Should().Equal("Travel");
        fixture.ViewModel.NewName.Should().BeEmpty();
        fixture.ViewModel.ErrorText.Should().BeNull();
    }

    /// <summary>
    /// Verifies the add command is disabled while the name is blank.
    /// </summary>
    [Fact]
    public void Add_BlankName_CannotExecute()
    {
        var fixture = new Fixture();

        fixture.ViewModel.AddCommand.CanExecute(null).Should().BeFalse();

        fixture.ViewModel.NewName = "Work";
        fixture.ViewModel.AddCommand.CanExecute(null).Should().BeTrue();
    }

    /// <summary>
    /// Verifies a duplicate name shows the localized message and not the exception text.
    /// </summary>
    [Fact]
    public async Task Add_DuplicateName_ShowsLocalizedError()
    {
        var fixture = new Fixture();
        fixture.Dispatcher.On<CreateLabelCommand>(_ => throw new InvalidOperationException("A label named 'Work' already exists."));
        await fixture.ViewModel.InitializeAsync();
        fixture.ViewModel.NewName = "Work";

        await fixture.ViewModel.AddCommand.ExecuteAsync(null);

        fixture.ViewModel.ErrorText.Should().Be(TestLocalizer.Chinese()["Labels_ErrorDuplicate"]);
        fixture.ViewModel.ErrorText.Should().NotContain("already exists");
        fixture.ViewModel.NewName.Should().Be("Work");
    }

    /// <summary>
    /// Verifies an invalid name (too long) shows the localized validation message.
    /// </summary>
    [Fact]
    public async Task Add_InvalidName_ShowsLocalizedValidationError()
    {
        var fixture = new Fixture();
        fixture.Dispatcher.On<CreateLabelCommand>(_ => throw new ArgumentException("Label name must be at most 50 characters."));
        await fixture.ViewModel.InitializeAsync();
        fixture.ViewModel.NewName = new string('x', 80);

        await fixture.ViewModel.AddCommand.ExecuteAsync(null);

        fixture.ViewModel.ErrorText.Should().Be(TestLocalizer.Chinese()["Labels_ErrorInvalid"]);
    }

    /// <summary>
    /// Verifies a later successful operation clears the previous error.
    /// </summary>
    [Fact]
    public async Task Add_AfterError_ClearsErrorOnSuccess()
    {
        var fixture = new Fixture();
        await fixture.ViewModel.InitializeAsync();
        fixture.ViewModel.NewName = "Work";
        fixture.Dispatcher.On<CreateLabelCommand>(_ => throw new InvalidOperationException("dup"));
        await fixture.ViewModel.AddCommand.ExecuteAsync(null);
        fixture.ViewModel.ErrorText.Should().NotBeNull();
        fixture.Dispatcher.On<CreateLabelCommand>(c => fixture.CreateStored(c));

        await fixture.ViewModel.AddCommand.ExecuteAsync(null);

        fixture.ViewModel.ErrorText.Should().BeNull();
    }

    /// <summary>
    /// Verifies a slash in a name makes the label a child of a group, as in the sidebar.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_SlashNames_BuildTree()
    {
        var fixture = new Fixture();
        fixture.Stored.AddRange([Label.Create("Work/A", "#E53935"), Label.Create("Work/B", "#E53935"), Label.Create("Home", "#1E88E5")]);

        await fixture.ViewModel.InitializeAsync();

        fixture.ViewModel.Nodes.Select(n => n.DisplayName).Should().Equal("Home", "Work");
        var group = fixture.ViewModel.Nodes.OfType<LabelGroupNodeViewModel>().Single();
        group.Children.Select(c => c.DisplayName).Should().Equal("A", "B");
        group.LabelCount.Should().Be(2);
    }

    /// <summary>
    /// Verifies moving a label reorders the shown level and stores the order of every label.
    /// </summary>
    [Fact]
    public async Task MoveAsync_ToNewIndex_ReordersNodesAndSendsOrder()
    {
        var fixture = new Fixture();
        fixture.Stored.AddRange([Label.Create("A", "#E53935"), Label.Create("B", "#E53935"), Label.Create("C", "#E53935")]);
        await fixture.ViewModel.InitializeAsync();
        var c = fixture.ViewModel.Nodes.OfType<LabelNodeViewModel>().Single(n => n.Name == "C");

        await fixture.ViewModel.MoveAsync(c, 0);

        fixture.ViewModel.Nodes.Select(n => n.DisplayName).Should().Equal("C", "A", "B");
        var sent = fixture.Dispatcher.Sent<ReorderLabelsCommand>().Should().ContainSingle().Which;
        sent.LabelIds.Should().Equal(fixture.ViewModel.Nodes.OfType<LabelNodeViewModel>().Select(n => n.Label.Id));
        fixture.ViewModel.ErrorText.Should().BeNull();
    }

    /// <summary>
    /// Verifies dropping a label where it already is sends nothing.
    /// </summary>
    [Fact]
    public async Task MoveAsync_SamePosition_SendsNothing()
    {
        var fixture = new Fixture();
        fixture.Stored.AddRange([Label.Create("A", "#E53935"), Label.Create("B", "#E53935")]);
        await fixture.ViewModel.InitializeAsync();
        var a = fixture.ViewModel.Nodes.OfType<LabelNodeViewModel>().Single(n => n.Name == "A");

        await fixture.ViewModel.MoveAsync(a, 0);

        fixture.Dispatcher.Sent<ReorderLabelsCommand>().Should().BeEmpty();
    }

    /// <summary>
    /// Verifies moving inside a group keeps the hierarchy and numbers the whole tree depth first.
    /// </summary>
    [Fact]
    public async Task MoveAsync_NestedLabels_RenumbersWholeTreeKeepingHierarchy()
    {
        var fixture = new Fixture();
        fixture.Stored.AddRange([Label.Create("Home", "#1E88E5"), Label.Create("Work/A", "#E53935"), Label.Create("Work/B", "#E53935")]);
        await fixture.ViewModel.InitializeAsync();
        var group = fixture.ViewModel.Nodes.OfType<LabelGroupNodeViewModel>().Single();
        var b = group.Children.OfType<LabelNodeViewModel>().Single(n => n.Name == "Work/B");

        await fixture.ViewModel.MoveAsync(b, 0);

        group.Children.Select(n => n.DisplayName).Should().Equal("B", "A");
        var sent = fixture.Dispatcher.Sent<ReorderLabelsCommand>().Should().ContainSingle().Which;
        sent.LabelIds.Select(id => fixture.Stored.Single(l => l.Id == id).Name).Should().Equal("Home", "Work/B", "Work/A");
    }

    /// <summary>
    /// Verifies moving a group takes the labels below it along and numbers the whole tree.
    /// </summary>
    [Fact]
    public async Task MoveAsync_Group_MovesWholeSubtreeAndRenumbers()
    {
        var fixture = new Fixture();
        fixture.Stored.AddRange([Label.Create("Home", "#1E88E5"), Label.Create("Work/A", "#E53935"), Label.Create("Work/B", "#E53935")]);
        await fixture.ViewModel.InitializeAsync();
        var group = fixture.ViewModel.Nodes.OfType<LabelGroupNodeViewModel>().Single();

        await fixture.ViewModel.MoveAsync(group, 0);

        fixture.ViewModel.Nodes.Select(n => n.DisplayName).Should().Equal("Work", "Home");
        var sent = fixture.Dispatcher.Sent<ReorderLabelsCommand>().Should().ContainSingle().Which;
        sent.LabelIds.Select(id => fixture.Stored.Single(l => l.Id == id).Name).Should().Equal("Work/A", "Work/B", "Home");
    }

    /// <summary>
    /// Verifies dropping a group where it already is sends nothing, and that its siblings are the top level.
    /// </summary>
    [Fact]
    public async Task MoveAsync_GroupSamePosition_SendsNothing()
    {
        var fixture = new Fixture();
        fixture.Stored.AddRange([Label.Create("Home", "#1E88E5"), Label.Create("Work/A", "#E53935")]);
        await fixture.ViewModel.InitializeAsync();
        var group = fixture.ViewModel.Nodes.OfType<LabelGroupNodeViewModel>().Single();
        var index = fixture.ViewModel.Nodes.ToList().IndexOf(group);

        await fixture.ViewModel.MoveAsync(group, index);

        fixture.Dispatcher.Sent<ReorderLabelsCommand>().Should().BeEmpty();
        fixture.ViewModel.GetSiblings(group).Should().BeEquivalentTo(fixture.ViewModel.Nodes);
    }

    /// <summary>
    /// Verifies a failed save shows the stored order again and keeps an error message.
    /// </summary>
    [Fact]
    public async Task MoveAsync_SaveFails_ReloadsStoredOrderAndShowsError()
    {
        var fixture = new Fixture();
        fixture.Stored.AddRange([Label.Create("A", "#E53935"), Label.Create("B", "#E53935")]);
        await fixture.ViewModel.InitializeAsync();
        fixture.Dispatcher.On<ReorderLabelsCommand>(_ => throw new IOException("disk"));
        var b = fixture.ViewModel.Nodes.OfType<LabelNodeViewModel>().Single(n => n.Name == "B");

        await fixture.ViewModel.MoveAsync(b, 0);

        fixture.ViewModel.Nodes.Select(n => n.DisplayName).Should().Equal("A", "B");
        fixture.ViewModel.ErrorText.Should().NotBeNullOrEmpty();
    }

    /// <summary>
    /// Verifies a drop that arrives while a save is running is ignored, so two saves never overlap.
    /// </summary>
    [Fact]
    public async Task MoveAsync_WhileSaving_IgnoresSecondDrop()
    {
        var fixture = new Fixture();
        fixture.Stored.AddRange([Label.Create("A", "#E53935"), Label.Create("B", "#E53935"), Label.Create("C", "#E53935")]);
        await fixture.ViewModel.InitializeAsync();
        var nodes = fixture.ViewModel.Nodes.OfType<LabelNodeViewModel>().ToList();
        var sends = 0;
        fixture.Dispatcher.On<ReorderLabelsCommand>(_ =>
        {
            sends++;

            // A second drop while this save runs: the guard returns at once, so waiting here cannot block.
            fixture.ViewModel.MoveAsync(nodes[1], 0).GetAwaiter().GetResult();
            return Unit.Value;
        });

        await fixture.ViewModel.MoveAsync(nodes[2], 0);

        sends.Should().Be(1);
        fixture.ViewModel.Nodes.Select(n => n.DisplayName).Should().Equal("C", "A", "B");
    }

    /// <summary>
    /// Verifies the siblings of a nested label are the children of its group.
    /// </summary>
    [Fact]
    public async Task GetSiblings_NestedLabel_ReturnsParentChildren()
    {
        var fixture = new Fixture();
        fixture.Stored.AddRange([Label.Create("Work/A", "#E53935"), Label.Create("Work/B", "#E53935")]);
        await fixture.ViewModel.InitializeAsync();
        var group = fixture.ViewModel.Nodes.OfType<LabelGroupNodeViewModel>().Single();

        var siblings = fixture.ViewModel.GetSiblings(group.Children.OfType<LabelNodeViewModel>().First());

        siblings.Should().BeEquivalentTo(group.Children);
    }

    /// <summary>
    /// Verifies no labels leave the list empty.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_NoLabels_HasNoLabels()
    {
        var fixture = new Fixture();

        await fixture.ViewModel.InitializeAsync();

        fixture.ViewModel.HasLabels.Should().BeFalse();
    }

    /// <summary>
    /// Verifies a group the user folded stays folded after the tree is rebuilt.
    /// </summary>
    [Fact]
    public async Task Reload_FoldedGroup_StaysFolded()
    {
        var fixture = new Fixture();
        fixture.Stored.AddRange([Label.Create("Work/A", "#E53935"), Label.Create("Work/B", "#E53935")]);
        await fixture.ViewModel.InitializeAsync();
        fixture.ViewModel.Nodes.Single().IsExpanded = false;
        fixture.ViewModel.NewName = "Home";

        await fixture.ViewModel.AddCommand.ExecuteAsync(null);

        fixture.ViewModel.Nodes.OfType<LabelGroupNodeViewModel>().Single().IsExpanded.Should().BeFalse();
    }

    /// <summary>
    /// Verifies editing sends the values chosen in the edit dialog and reloads.
    /// </summary>
    [Fact]
    public async Task Edit_ChangedInDialog_SendsUpdateCommand()
    {
        var fixture = new Fixture();
        var work = Label.Create("Work", "#E53935");
        fixture.Stored.Add(work);
        fixture.Dialogs.EditLabelResult = new LabelEdit("Office", "#1E88E5");
        await fixture.ViewModel.InitializeAsync();

        await fixture.ViewModel.EditCommand.ExecuteAsync(fixture.ViewModel.Nodes.OfType<LabelNodeViewModel>().Single());

        var sent = fixture.Dispatcher.Sent<UpdateLabelCommand>().Should().ContainSingle().Which;
        sent.LabelId.Should().Be(work.Id);
        sent.Name.Should().Be("Office");
        sent.Color.Should().Be("#1E88E5");
        fixture.Dispatcher.Sent<GetLabelsQuery>().Should().HaveCount(2);
    }

    /// <summary>
    /// Verifies cancelling the edit dialog sends nothing.
    /// </summary>
    [Fact]
    public async Task Edit_Cancelled_SendsNothing()
    {
        var fixture = new Fixture();
        fixture.Stored.Add(Label.Create("Work", "#E53935"));
        fixture.Dialogs.EditLabelResult = null;
        await fixture.ViewModel.InitializeAsync();

        await fixture.ViewModel.EditCommand.ExecuteAsync(fixture.ViewModel.Nodes.OfType<LabelNodeViewModel>().Single());

        fixture.Dispatcher.Sent<UpdateLabelCommand>().Should().BeEmpty();
        fixture.ViewModel.ErrorText.Should().BeNull();
    }

    /// <summary>
    /// Verifies a duplicate name on edit shows the localized error.
    /// </summary>
    [Fact]
    public async Task Edit_DuplicateName_ShowsLocalizedError()
    {
        var fixture = new Fixture();
        fixture.Stored.Add(Label.Create("Work", "#E53935"));
        fixture.Dialogs.EditLabelResult = new LabelEdit("Home", "#E53935");
        fixture.Dispatcher.On<UpdateLabelCommand>(_ => throw new InvalidOperationException("A label named 'Home' already exists."));
        await fixture.ViewModel.InitializeAsync();

        await fixture.ViewModel.EditCommand.ExecuteAsync(fixture.ViewModel.Nodes.OfType<LabelNodeViewModel>().Single());

        fixture.ViewModel.ErrorText.Should().Be(TestLocalizer.Chinese()["Labels_ErrorDuplicate"]);
    }

    /// <summary>
    /// Verifies deleting a label asks first, then sends the delete command and removes the row.
    /// </summary>
    [Fact]
    public async Task Delete_Confirmed_SendsDeleteAndRemovesFromTree()
    {
        var fixture = new Fixture();
        var work = Label.Create("Work", "#E53935");
        fixture.Stored.AddRange([work, Label.Create("Home", "#1E88E5")]);
        fixture.Dialogs.ConfirmResult = true;
        await fixture.ViewModel.InitializeAsync();
        var node = fixture.ViewModel.Nodes.OfType<LabelNodeViewModel>().Single(n => n.Name == "Work");

        await fixture.ViewModel.DeleteCommand.ExecuteAsync(node);

        fixture.Dispatcher.Sent<DeleteLabelCommand>().Should().ContainSingle().Which.LabelId.Should().Be(work.Id);
        fixture.ViewModel.Nodes.Select(n => n.DisplayName).Should().Equal("Home");
    }

    /// <summary>
    /// Verifies declining the confirmation keeps the label.
    /// </summary>
    [Fact]
    public async Task Delete_Declined_SendsNothing()
    {
        var fixture = new Fixture();
        fixture.Stored.Add(Label.Create("Work", "#E53935"));
        fixture.Dialogs.ConfirmResult = false;
        await fixture.ViewModel.InitializeAsync();

        await fixture.ViewModel.DeleteCommand.ExecuteAsync(fixture.ViewModel.Nodes.OfType<LabelNodeViewModel>().Single());

        fixture.Dispatcher.Sent<DeleteLabelCommand>().Should().BeEmpty();
        fixture.ViewModel.Nodes.Should().ContainSingle();
    }

    /// <summary>
    /// Verifies a failing delete is reported instead of thrown.
    /// </summary>
    [Fact]
    public async Task Delete_Fails_ShowsLocalizedError()
    {
        var fixture = new Fixture();
        fixture.Stored.Add(Label.Create("Work", "#E53935"));
        fixture.Dialogs.ConfirmResult = true;
        fixture.Dispatcher.On<DeleteLabelCommand>(_ => throw new IOException("disk"));
        await fixture.ViewModel.InitializeAsync();

        await fixture.ViewModel.DeleteCommand.ExecuteAsync(fixture.ViewModel.Nodes.OfType<LabelNodeViewModel>().Single());

        fixture.ViewModel.ErrorText.Should().StartWith(TestLocalizer.Chinese()["Error_DeleteLabel"]);
        fixture.ViewModel.Nodes.Should().ContainSingle();
    }

    /// <summary>
    /// Verifies renaming a group sends the group command with the new path.
    /// </summary>
    [Fact]
    public async Task RenameGroup_ChangedInDialog_SendsGroupCommand()
    {
        var fixture = new Fixture();
        fixture.Stored.AddRange([Label.Create("Work/A", "#E53935"), Label.Create("Work/B", "#E53935")]);
        fixture.Dialogs.EditLabelResult = new LabelEdit("Job", null);
        await fixture.ViewModel.InitializeAsync();

        await fixture.ViewModel.RenameGroupCommand.ExecuteAsync(fixture.ViewModel.Nodes.OfType<LabelGroupNodeViewModel>().Single());

        var sent = fixture.Dispatcher.Sent<RenameLabelGroupCommand>().Should().ContainSingle().Which;
        sent.OldPath.Should().Be("Work");
        sent.NewPath.Should().Be("Job");
    }

    /// <summary>
    /// Verifies deleting a group asks first, then sends the group command.
    /// </summary>
    [Fact]
    public async Task DeleteGroup_Confirmed_SendsGroupCommand()
    {
        var fixture = new Fixture();
        fixture.Stored.AddRange([Label.Create("Work/A", "#E53935"), Label.Create("Work/B", "#E53935")]);
        fixture.Dialogs.ConfirmResult = true;
        await fixture.ViewModel.InitializeAsync();

        await fixture.ViewModel.DeleteGroupCommand.ExecuteAsync(fixture.ViewModel.Nodes.OfType<LabelGroupNodeViewModel>().Single());

        fixture.Dispatcher.Sent<DeleteLabelGroupCommand>().Should().ContainSingle().Which.Path.Should().Be("Work");
    }
}
