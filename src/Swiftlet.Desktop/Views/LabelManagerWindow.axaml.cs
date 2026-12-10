using Avalonia.Controls;
using Swiftlet.Desktop.Controls;
using Swiftlet.Desktop.ViewModels;

namespace Swiftlet.Desktop.Views;

/// <summary>
/// The dialog for adding, renaming, recoloring, reordering and deleting labels.
/// </summary>
public partial class LabelManagerWindow : Window
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LabelManagerWindow"/> class.
    /// </summary>
    public LabelManagerWindow()
    {
        InitializeComponent();

        // The view model is set after construction, so the callbacks look it up when a drag happens.
        LabelDragBehavior.Attach(LabelTree, LabelDropLine,
            node => (DataContext as LabelManagerViewModel)?.GetSiblings(node),
            (node, index) => (DataContext as LabelManagerViewModel)?.MoveAsync(node, index) ?? Task.CompletedTask);
    }
}
