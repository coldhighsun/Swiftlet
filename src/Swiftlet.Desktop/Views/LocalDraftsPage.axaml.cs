using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Swiftlet.Desktop.ViewModels.Main;

namespace Swiftlet.Desktop.Views;

/// <summary>
/// The page listing the drafts kept locally.
/// </summary>
public partial class LocalDraftsPage : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LocalDraftsPage"/> class.
    /// </summary>
    public LocalDraftsPage()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Opens the draft that was double clicked; a double click on a button is left to the button.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnDraftDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Avalonia.Visual { } source
            && source.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }

        if (DataContext is LocalDraftsPageViewModel { SelectedRow: { } row } viewModel)
        {
            viewModel.OpenCommand.Execute(row);
        }
    }

    /// <summary>
    /// Continues writing the selected draft on Enter and deletes it on Delete.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnDraftKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not LocalDraftsPageViewModel { SelectedRow: { } row } viewModel)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            viewModel.OpenCommand.Execute(row);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete || (e.Key == Key.Back && OperatingSystem.IsMacOS()))
        {
            viewModel.DeleteCommand.Execute(row);
            e.Handled = true;
        }
    }
}
