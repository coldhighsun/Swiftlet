using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Swiftlet.Desktop.Views;

/// <summary>
/// The message actions that fold into a menu when there is little room: AI, labels, colors, browser and archive.
/// </summary>
public partial class ReaderSecondaryActions : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ReaderSecondaryActions"/> class.
    /// </summary>
    public ReaderSecondaryActions()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Closes the priority flyout after a choice; the button's own command still runs.
    /// </summary>
    /// <param name="sender">The clicked button.</param>
    /// <param name="e">The event arguments.</param>
    private void OnPriorityChosen(object? sender, RoutedEventArgs e)
    {
        PriorityButton.Flyout?.Hide();
    }
}
