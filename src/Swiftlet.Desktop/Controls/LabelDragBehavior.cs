using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Swiftlet.Desktop.ViewModels.Main;

namespace Swiftlet.Desktop.Controls;

/// <summary>
/// Lets the user drag a label or a label group of a label tree up or down to change the order of the labels.
/// A node can only be moved among the nodes of its own level, so the <c>/</c> hierarchy stays as the names define it.
/// </summary>
public sealed class LabelDragBehavior
{
    /// <summary>
    /// The distance in pixels the pointer must move with the button held before a drag starts.
    /// </summary>
    private const double DragThreshold = 6;

    /// <summary>
    /// The data format of a label being dragged; the dragged node itself is kept in <see cref="_dragging"/>.
    /// </summary>
    private static readonly DataFormat<string> LabelFormat = DataFormat.CreateStringApplicationFormat("swiftlet-label");

    /// <summary>
    /// The tree the behavior is attached to.
    /// </summary>
    private readonly TreeView _tree;

    /// <summary>
    /// The line showing where the dragged label will be dropped; shared with the account drag, which never runs at the
    /// same time.
    /// </summary>
    private readonly Control _dropLine;

    /// <summary>
    /// Gets the nodes of the level a label sits in, or <see langword="null"/> when the label is not in the tree.
    /// </summary>
    private readonly Func<LabelTreeNode, IReadOnlyList<LabelTreeNode>?> _siblings;

    /// <summary>
    /// Moves a label or group node to a new position among its siblings.
    /// </summary>
    private readonly Func<LabelTreeNode, int, Task> _move;

    /// <summary>
    /// The press that may turn into a drag, or <see langword="null"/>.
    /// </summary>
    private PointerPressedEventArgs? _pressed;

    /// <summary>
    /// The label or group node under the pressed pointer, or <see langword="null"/>.
    /// </summary>
    private LabelTreeNode? _pressedNode;

    /// <summary>
    /// The position of the press, relative to the tree.
    /// </summary>
    private Point _pressPoint;

    /// <summary>
    /// The label or group node being dragged, or <see langword="null"/> when no drag of ours is running.
    /// </summary>
    private LabelTreeNode? _dragging;

    /// <summary>
    /// Initializes a new instance of the <see cref="LabelDragBehavior"/> class.
    /// </summary>
    /// <param name="tree">The tree to attach to.</param>
    /// <param name="dropLine">The control used as drop indicator; it must sit in the same grid as the tree.</param>
    /// <param name="siblings">Gets the nodes of the level a label sits in.</param>
    /// <param name="move">Moves a label or group node to a new index among its siblings.</param>
    private LabelDragBehavior(
        TreeView tree,
        Control dropLine,
        Func<LabelTreeNode, IReadOnlyList<LabelTreeNode>?> siblings,
        Func<LabelTreeNode, int, Task> move)
    {
        _tree = tree;
        _dropLine = dropLine;
        _siblings = siblings;
        _move = move;
    }

    /// <summary>
    /// Attaches the behavior to a tree. Attach it after the account behavior, so that handler marks a drag of its own as
    /// handled first and this one answers every other drag.
    /// </summary>
    /// <param name="tree">The tree to attach to.</param>
    /// <param name="dropLine">The control used as drop indicator; it must sit in the same grid as the tree.</param>
    /// <param name="siblings">Gets the nodes of the level a label sits in.</param>
    /// <param name="move">Moves a label or group node to a new index among its siblings.</param>
    /// <returns>The attached behavior.</returns>
    public static LabelDragBehavior Attach(
        TreeView tree,
        Control dropLine,
        Func<LabelTreeNode, IReadOnlyList<LabelTreeNode>?> siblings,
        Func<LabelTreeNode, int, Task> move)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(dropLine);
        ArgumentNullException.ThrowIfNull(siblings);
        ArgumentNullException.ThrowIfNull(move);

        var behavior = new LabelDragBehavior(tree, dropLine, siblings, move);
        tree.AddHandler(InputElement.PointerPressedEvent, behavior.OnPointerPressed, RoutingStrategies.Tunnel);
        tree.AddHandler(InputElement.PointerMovedEvent, behavior.OnPointerMovedAsync, RoutingStrategies.Tunnel);
        tree.AddHandler(InputElement.PointerReleasedEvent, behavior.OnPointerReleased, RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(tree, true);
        tree.AddHandler(DragDrop.DragOverEvent, behavior.OnDragOver);
        tree.AddHandler(DragDrop.DragLeaveEvent, behavior.OnDragLeave);
        tree.AddHandler(DragDrop.DropEvent, behavior.OnDropAsync);
        return behavior;
    }

    /// <summary>
    /// Remembers a press on a label row, the possible start of a drag.
    /// </summary>
    /// <param name="sender">The tree.</param>
    /// <param name="e">The event arguments.</param>
    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressed = null;
        _pressedNode = null;
        if (!e.GetCurrentPoint(_tree).Properties.IsLeftButtonPressed)
        {
            return;
        }

        // Pressing a button of a row (the fold arrow, edit, delete) is a click on it, not the start of a drag.
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }

        if (FindNode(e.Source) is { } node)
        {
            _pressed = e;
            _pressedNode = node;
            _pressPoint = e.GetPosition(_tree);
        }
    }

    /// <summary>
    /// Starts the drag once the pointer has moved far enough from the press.
    /// </summary>
    /// <param name="sender">The tree.</param>
    /// <param name="e">The event arguments.</param>
    private async void OnPointerMovedAsync(object? sender, PointerEventArgs e)
    {
        if (_pressed is not { } pressed || _pressedNode is not { } node || _dragging is not null)
        {
            return;
        }

        var distance = e.GetPosition(_tree) - _pressPoint;
        if (Math.Abs(distance.X) < DragThreshold && Math.Abs(distance.Y) < DragThreshold)
        {
            return;
        }

        _pressed = null;
        _pressedNode = null;
        _dragging = node;
        try
        {
            var item = new DataTransferItem();
            item.Set(LabelFormat, node is LabelNodeViewModel label ? label.Label.Id.ToString() : node.Path);
            var transfer = new DataTransfer();
            transfer.Add(item);
            await DragDrop.DoDragDropAsync(pressed, transfer, DragDropEffects.Move);
        }
        finally
        {
            _dragging = null;
            _dropLine.IsVisible = false;
        }
    }

    /// <summary>
    /// Forgets a press that ended without a drag.
    /// </summary>
    /// <param name="sender">The tree.</param>
    /// <param name="e">The event arguments.</param>
    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _pressed = null;
        _pressedNode = null;
    }

    /// <summary>
    /// Shows where the dragged label would be dropped.
    /// </summary>
    /// <param name="sender">The tree.</param>
    /// <param name="e">The event arguments.</param>
    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (_dragging is not { } node || !e.DataTransfer.Contains(LabelFormat))
        {
            e.DragEffects = DragDropEffects.None;
            _dropLine.IsVisible = false;
            return;
        }

        if (FindSlot(node, e.GetPosition(_tree).Y) is not { } slot)
        {
            e.DragEffects = DragDropEffects.None;
            _dropLine.IsVisible = false;
            e.Handled = true;
            return;
        }

        _dropLine.Margin = new Thickness(_tree.Margin.Left + slot.LineX, slot.LineY - 1, _tree.Margin.Right, 0);
        _dropLine.IsVisible = true;
        e.DragEffects = DragDropEffects.Move;
        e.Handled = true;
    }

    /// <summary>
    /// Hides the drop indicator when the pointer leaves the tree.
    /// </summary>
    /// <param name="sender">The tree.</param>
    /// <param name="e">The event arguments.</param>
    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        _dropLine.IsVisible = false;
    }

    /// <summary>
    /// Moves the dragged label to the slot under the pointer.
    /// </summary>
    /// <param name="sender">The tree.</param>
    /// <param name="e">The event arguments.</param>
    private async void OnDropAsync(object? sender, DragEventArgs e)
    {
        _dropLine.IsVisible = false;
        if (_dragging is not { } node || !e.DataTransfer.Contains(LabelFormat))
        {
            return;
        }

        e.Handled = true;
        if (FindSlot(node, e.GetPosition(_tree).Y) is not { } slot || _siblings(node) is not { } siblings)
        {
            return;
        }

        // The slot is a position among all siblings; once the dragged one is taken out, later slots shift up by one.
        var oldIndex = IndexOf(siblings, node);
        var newIndex = slot.Before > oldIndex ? slot.Before - 1 : slot.Before;
        await _move(node, newIndex);
    }

    /// <summary>
    /// Finds the label or group the pointer is over, looking at the nearest data context of a visual.
    /// </summary>
    /// <param name="source">The event source.</param>
    /// <returns>The label or group node, or <see langword="null"/> when the pointer is not over a label or group row.</returns>
    private static LabelTreeNode? FindNode(object? source)
    {
        for (var visual = source as Visual; visual is not null; visual = visual.GetVisualParent())
        {
            if (visual is StyledElement { DataContext: { } context })
            {
                // The "Labels" section node is neither, so it stays where it is.
                return context is LabelNodeViewModel or LabelGroupNodeViewModel ? (LabelTreeNode)context : null;
            }
        }

        return null;
    }

    /// <summary>
    /// Finds the position of a node in a list of nodes by reference.
    /// </summary>
    /// <param name="nodes">The nodes.</param>
    /// <param name="node">The node to find.</param>
    /// <returns>The index, or -1.</returns>
    private static int IndexOf(IReadOnlyList<LabelTreeNode> nodes, LabelTreeNode node)
    {
        for (var i = 0; i < nodes.Count; i++)
        {
            if (ReferenceEquals(nodes[i], node))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Finds the gap between the siblings of a label closest to a vertical position.
    /// </summary>
    /// <param name="node">The dragged label or group.</param>
    /// <param name="y">The position, relative to the tree.</param>
    /// <returns>The index of the sibling the dragged one would be put before (the sibling count for the end), and the
    /// position of the gap; <see langword="null"/> when the siblings are not on screen.</returns>
    private (int Before, double LineY, double LineX)? FindSlot(LabelTreeNode node, double y)
    {
        if (_siblings(node) is not { } siblings)
        {
            return null;
        }

        // Nested items are not reachable through the tree's own container lookup, so the visuals are searched.
        var containers = _tree.GetVisualDescendants().OfType<TreeViewItem>().ToList();
        double lineY = 0;
        double lineX = 0;
        var found = false;
        for (var i = 0; i < siblings.Count; i++)
        {
            var container = containers.Find(c => ReferenceEquals(c.DataContext, siblings[i]));
            if (container is null)
            {
                continue;
            }

            var top = container.TranslatePoint(default, _tree)?.Y ?? 0;
            var header = container.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "PART_Header");
            var headerHeight = header?.Bounds.Height ?? container.Bounds.Height;
            lineX = header?.TranslatePoint(default, _tree)?.X ?? 0;
            found = true;
            if (y < top + (headerHeight / 2))
            {
                return (i, top, lineX);
            }

            // An expanded label owns its children as well; the gap after it lies below them.
            lineY = top + container.Bounds.Height;
        }

        return found ? (siblings.Count, lineY, lineX) : null;
    }
}
