using AwesomeAssertions;
using Swiftlet.Desktop.ViewModels;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests for <see cref="EditLabelViewModel"/>.
/// </summary>
public sealed class EditLabelViewModelTests
{
    /// <summary>
    /// Verifies saving a label returns the entered name and color and closes the dialog.
    /// </summary>
    [Fact]
    public void Save_Label_ReturnsNameAndColorAndCloses()
    {
        var viewModel = new EditLabelViewModel(TestLocalizer.English(), "Work", "#E53935") { Name = " Job ", Color = "#1E88E5" };
        var closed = 0;
        viewModel.CloseRequested += (_, _) => closed++;

        viewModel.SaveCommand.Execute(null);

        viewModel.Result.Should().Be(new LabelEdit("Job", "#1E88E5"));
        closed.Should().Be(1);
        viewModel.ShowColor.Should().BeTrue();
        viewModel.Title.Should().Be("Edit label");
    }

    /// <summary>
    /// Verifies a group has no color to choose and returns none.
    /// </summary>
    [Fact]
    public void Save_Group_ReturnsNoColor()
    {
        var viewModel = new EditLabelViewModel(TestLocalizer.English(), "Work", null) { Name = "Job" };

        viewModel.SaveCommand.Execute(null);

        viewModel.ShowColor.Should().BeFalse();
        viewModel.Result.Should().Be(new LabelEdit("Job", null));
        viewModel.Title.Should().Be("Rename group");
    }

    /// <summary>
    /// Verifies a blank name cannot be saved.
    /// </summary>
    [Fact]
    public void Save_BlankName_IsNotAllowed()
    {
        var viewModel = new EditLabelViewModel(TestLocalizer.English(), "Work", "#E53935") { Name = "  " };

        viewModel.SaveCommand.CanExecute(null).Should().BeFalse();
    }

    /// <summary>
    /// Verifies cancelling returns nothing and closes the dialog.
    /// </summary>
    [Fact]
    public void Cancel_AfterEditing_ReturnsNothing()
    {
        var viewModel = new EditLabelViewModel(TestLocalizer.English(), "Work", "#E53935") { Name = "Job" };
        var closed = 0;
        viewModel.CloseRequested += (_, _) => closed++;

        viewModel.CancelCommand.Execute(null);

        viewModel.Result.Should().BeNull();
        closed.Should().Be(1);
    }

    /// <summary>
    /// Verifies a color that is no preset is still offered, so the current color can be kept.
    /// </summary>
    [Fact]
    public void ColorOptions_CustomColor_IsOffered()
    {
        var viewModel = new EditLabelViewModel(TestLocalizer.English(), "Work", "#010203");

        viewModel.ColorOptions.Should().Contain("#010203");
    }
}
