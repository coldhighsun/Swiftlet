using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Swiftlet.Desktop.ViewModels.Main;

namespace Swiftlet.Desktop.Controls;

/// <summary>
/// Binds the folded state of the label tree items and of the unified inbox item to their view models. It is applied by a style to every tree item,
/// because the container event of the tree is not raised for the deeper levels.
/// </summary>
public static class LabelTreeBehavior
{
    /// <summary>
    /// Identifies the attached property that switches the binding on for a tree item.
    /// </summary>
    public static readonly AttachedProperty<bool> BindExpandedProperty =
        AvaloniaProperty.RegisterAttached<TreeViewItem, TreeViewItem, bool>("BindExpanded");

    /// <summary>
    /// Initializes static members of the <see cref="LabelTreeBehavior"/> class.
    /// </summary>
    static LabelTreeBehavior()
    {
        BindExpandedProperty.Changed.AddClassHandler<TreeViewItem>(OnBindExpandedChanged);
    }

    /// <summary>
    /// Gets whether the item follows the folded state of its view model.
    /// </summary>
    /// <param name="item">The tree item.</param>
    /// <returns>The value.</returns>
    public static bool GetBindExpanded(TreeViewItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.GetValue(BindExpandedProperty);
    }

    /// <summary>
    /// Sets whether the item follows the folded state of its view model.
    /// </summary>
    /// <param name="item">The tree item.</param>
    /// <param name="value">The value.</param>
    public static void SetBindExpanded(TreeViewItem item, bool value)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.SetValue(BindExpandedProperty, value);
    }

    /// <summary>
    /// Starts following the view model of an item, now and whenever the item gets another one.
    /// </summary>
    /// <param name="item">The tree item.</param>
    /// <param name="e">The change.</param>
    private static void OnBindExpandedChanged(TreeViewItem item, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true)
        {
            return;
        }

        item.DataContextChanged += (_, _) => Apply(item);
        Apply(item);
    }

    /// <summary>
    /// Binds the item to its view model when that is the unified inbox or a node of the label tree; other items keep their own handling.
    /// </summary>
    /// <param name="item">The tree item.</param>
    private static void Apply(TreeViewItem item)
    {
        if (item.DataContext is UnifiedInboxNodeViewModel)
        {
            item.Bind(
                TreeViewItem.IsExpandedProperty,
                new Binding(nameof(UnifiedInboxNodeViewModel.IsExpanded)) { Mode = BindingMode.TwoWay });
        }
        else if (item.DataContext is LabelTreeNode)
        {
            item.Bind(
                TreeViewItem.IsExpandedProperty,
                new Binding(nameof(LabelTreeNode.IsExpanded)) { Mode = BindingMode.TwoWay });
        }
    }
}
