using Avalonia.Controls;
using Swiftlet.Desktop.ViewModels.Settings;

namespace Swiftlet.Desktop.Views;

/// <summary>
/// The dialog for changing application settings.
/// </summary>
public partial class SettingsWindow : Window
{
    /// <summary>
    /// Whether the selected page is being put back, so that doing so is not taken for another choice of the user.
    /// </summary>
    private bool _reverting;

    /// <summary>
    /// Initializes a new instance of the <see cref="SettingsWindow"/> class.
    /// </summary>
    public SettingsWindow()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        // Only a close by the user is held back: quitting the application and signing out must go through, and the
        // Close button asks by itself before it closes the window programmatically.
        if (e is { CloseReason: WindowCloseReason.WindowClosing, IsProgrammatic: false }
            && DataContext is SettingsViewModel { Ai.HasUnsavedChanges: true })
        {
            e.Cancel = true;
            _ = AskThenCloseAsync();
        }

        base.OnClosing(e);
    }

    /// <summary>
    /// Asks about the unsaved AI settings after the user closed the window, and closes it if they may be dropped.
    /// </summary>
    /// <returns>A task that completes when the question was answered.</returns>
    private async Task AskThenCloseAsync()
    {
        if (DataContext is SettingsViewModel viewModel && await viewModel.ConfirmLeaveAiAsync())
        {
            Close();
        }
    }

    /// <summary>
    /// Holds the user on the AI page when they leave it with unsaved service settings, until they agree to drop them.
    /// </summary>
    /// <param name="sender">The page list.</param>
    /// <param name="e">The event data.</param>
    private void OnPageChanged(object? sender, SelectionChangedEventArgs e)
    {
        // Selection changes of lists inside the pages bubble up to here; only the page list itself matters.
        if (_reverting
            || !ReferenceEquals(e.Source, sender)
            || sender is not TabControl tabs
            || DataContext is not SettingsViewModel { Ai.HasUnsavedChanges: true } viewModel
            || e.RemovedItems.Count == 0
            || e.RemovedItems[0] is not TabItem { Content: SettingsPages.AiPage } left
            || e.AddedItems.Count == 0)
        {
            return;
        }

        var target = e.AddedItems[0];
        _reverting = true;
        tabs.SelectedItem = left;
        _reverting = false;
        _ = LeaveAiPageAsync(tabs, viewModel, target);
    }

    /// <summary>
    /// Asks, and moves on to the page the user chose when the unsaved settings may be dropped.
    /// </summary>
    /// <param name="tabs">The page list.</param>
    /// <param name="viewModel">The view model of the window.</param>
    /// <param name="target">The page the user chose.</param>
    /// <returns>A task that completes when the question was answered.</returns>
    private async Task LeaveAiPageAsync(TabControl tabs, SettingsViewModel viewModel, object? target)
    {
        if (!await viewModel.ConfirmLeaveAiAsync())
        {
            return;
        }

        _reverting = true;
        tabs.SelectedItem = target;
        _reverting = false;
    }
}
