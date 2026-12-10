using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Swiftlet.Application.Labels;
using Swiftlet.Desktop.Localization;
using Swiftlet.Desktop.Services;
using Swiftlet.Desktop.ViewModels.Main;

namespace Swiftlet.Desktop.ViewModels;

/// <summary>
/// The view model of the label manager dialog: lists the labels as a tree, adds labels, and edits or deletes them with the same dialogs as the sidebar tree.
/// </summary>
public sealed partial class LabelManagerViewModel : ObservableObject
{
    /// <summary>
    /// The preset colors offered for labels.
    /// </summary>
    internal static readonly string[] PresetColors = [.. LabelPalette.Colors];

    /// <summary>
    /// The request dispatcher.
    /// </summary>
    private readonly IRequestDispatcher _dispatcher;

    /// <summary>
    /// The localizer.
    /// </summary>
    private readonly ILocalizer _localizer;

    /// <summary>
    /// Edits and deletes labels and groups.
    /// </summary>
    private readonly LabelEditor _editor;

    /// <summary>
    /// The paths of the groups the user folded in this window; kept across reloads, not saved.
    /// </summary>
    private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);

    /// <summary>
    /// The root of the shown tree, whose children are <see cref="Nodes"/>; <see langword="null"/> before the first load.
    /// </summary>
    private LabelTreeNode? _root;

    /// <summary>
    /// Whether a move is being saved; a drop in the meantime is ignored, so two saves never overlap.
    /// </summary>
    private bool _isMoving;

    /// <summary>
    /// Initializes a new instance of the <see cref="LabelManagerViewModel"/> class.
    /// </summary>
    /// <param name="dispatcher">The request dispatcher.</param>
    /// <param name="dialogs">The dialog service, for the edit dialog and the confirmations.</param>
    /// <param name="localizer">The localizer.</param>
    public LabelManagerViewModel(IRequestDispatcher dispatcher, IDialogService dialogs, ILocalizer localizer)
    {
        _dispatcher = dispatcher;
        _localizer = localizer;
        _editor = new LabelEditor(dispatcher, dialogs, localizer);
        Nodes = [];
        NewName = string.Empty;
        NewColor = PresetColors[0];
    }

    /// <summary>
    /// Raised when the dialog should close.
    /// </summary>
    public event EventHandler? CloseRequested;

    /// <summary>
    /// Gets the preset colors offered for new labels.
    /// </summary>
    public IReadOnlyList<string> ColorOptions { get; } = PresetColors;

    /// <summary>
    /// Gets or sets the top level of the label tree: labels and groups, in the saved order.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLabels))]
    public partial IReadOnlyList<LabelTreeNode> Nodes { get; set; }

    /// <summary>
    /// Gets a value indicating whether there is any label to show.
    /// </summary>
    public bool HasLabels => Nodes.Count > 0;

    /// <summary>
    /// Gets or sets the name of the label to add.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial string NewName { get; set; }

    /// <summary>
    /// Gets or sets the color of the label to add, as <c>#RRGGBB</c>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewBrush))]
    public partial string NewColor { get; set; }

    /// <summary>
    /// Gets the brush painting the swatch of the label to add.
    /// </summary>
    public IBrush NewBrush => new SolidColorBrush(Avalonia.Media.Color.Parse(NewColor));

    /// <summary>
    /// Gets or sets the localized error of the last failed operation, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? ErrorText { get; set; }

    /// <summary>
    /// Loads the labels.
    /// </summary>
    /// <returns>A task that completes when the list is shown.</returns>
    public async Task InitializeAsync()
    {
        await RunAsync(ReloadAsync);
    }

    /// <summary>
    /// Adds a label from the new-label fields.
    /// </summary>
    /// <returns>A task that completes when the label has been added.</returns>
    [RelayCommand(CanExecute = nameof(CanAdd))]
    private async Task AddAsync()
    {
        await RunAsync(async () =>
        {
            await _dispatcher.SendAsync(new CreateLabelCommand(NewName, NewColor));
            NewName = string.Empty;
            await ReloadAsync();
        });
    }

    /// <summary>
    /// Edits the name and color of a label in the edit dialog.
    /// </summary>
    /// <param name="node">The label node.</param>
    /// <returns>A task that completes when the label has been saved or the dialog was cancelled.</returns>
    [RelayCommand]
    private async Task EditAsync(LabelNodeViewModel? node)
    {
        ArgumentNullException.ThrowIfNull(node);
        await ApplyAsync(await _editor.EditAsync(node));
    }

    /// <summary>
    /// Deletes a label after a confirmation; messages that carried it are kept.
    /// </summary>
    /// <param name="node">The label node.</param>
    /// <returns>A task that completes when the label has been deleted or the action was cancelled.</returns>
    [RelayCommand]
    private async Task DeleteAsync(LabelNodeViewModel? node)
    {
        ArgumentNullException.ThrowIfNull(node);
        await ApplyAsync(await _editor.DeleteAsync(node));
    }

    /// <summary>
    /// Renames a group, which gives every label below it the new prefix.
    /// </summary>
    /// <param name="node">The group node.</param>
    /// <returns>A task that completes when the group has been renamed or the dialog was cancelled.</returns>
    [RelayCommand]
    private async Task RenameGroupAsync(LabelGroupNodeViewModel? node)
    {
        ArgumentNullException.ThrowIfNull(node);
        await ApplyAsync(await _editor.RenameGroupAsync(node));
    }

    /// <summary>
    /// Deletes a group with every label below it, after a confirmation; messages are kept.
    /// </summary>
    /// <param name="node">The group node.</param>
    /// <returns>A task that completes when the labels have been deleted or the action was cancelled.</returns>
    [RelayCommand]
    private async Task DeleteGroupAsync(LabelGroupNodeViewModel? node)
    {
        ArgumentNullException.ThrowIfNull(node);
        await ApplyAsync(await _editor.DeleteGroupAsync(node));
    }

    /// <summary>
    /// Asks the dialog to close.
    /// </summary>
    [RelayCommand]
    private void Close()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Gets a value indicating whether a label can be added.
    /// </summary>
    private bool CanAdd => !string.IsNullOrWhiteSpace(NewName);

    /// <summary>
    /// Shows the outcome of a label operation and reloads the tree, unless nothing was sent.
    /// </summary>
    /// <param name="change">What the operation did.</param>
    /// <returns>A task that completes when the tree is up to date.</returns>
    private async Task ApplyAsync(LabelChange change)
    {
        if (!change.Attempted)
        {
            return;
        }

        await RunAsync(ReloadAsync);
        if (change.Error is not null)
        {
            ErrorText = change.Error;
        }
    }

    /// <summary>
    /// Rebuilds the tree from the stored labels.
    /// </summary>
    /// <returns>A task that completes when the tree is replaced.</returns>
    private async Task ReloadAsync()
    {
        var labels = await _dispatcher.SendAsync(new GetLabelsQuery());
        var root = LabelTreeBuilder.Build(labels, string.Empty, _collapsed);
        Subscribe(root);
        _root = root;
        Nodes = root.Children;
    }

    /// <summary>
    /// Gets the nodes of the level a label or group sits in, in the order they are shown.
    /// </summary>
    /// <param name="node">The label or group node.</param>
    /// <returns>The nodes of its level, or <see langword="null"/> when the label is not in the tree.</returns>
    public IReadOnlyList<LabelTreeNode>? GetSiblings(LabelTreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return _root is null ? null : LabelTreeBuilder.FindParent(_root, node)?.Children;
    }

    /// <summary>
    /// Moves a label or group node to a new position among the nodes of its level and stores the order.
    /// </summary>
    /// <param name="node">The label or group node to move.</param>
    /// <param name="newIndex">The position among its siblings the node should end up at.</param>
    /// <returns>A task that completes when the order is saved, or the tree was reloaded after a failure.</returns>
    public async Task MoveAsync(LabelTreeNode node, int newIndex)
    {
        ArgumentNullException.ThrowIfNull(node);

        var root = _root;
        if (_isMoving || root is null || LabelTreeBuilder.FindParent(root, node) is not { } parent)
        {
            return;
        }

        var oldIndex = parent.Children.IndexOf(node);
        newIndex = Math.Clamp(newIndex, 0, parent.Children.Count - 1);
        if (oldIndex < 0 || newIndex == oldIndex)
        {
            return;
        }

        _isMoving = true;
        try
        {
            parent.Children.Move(oldIndex, newIndex);

            // Every label is numbered by its place in the whole tree, so the order of any level follows from it.
            var ordered = LabelTreeBuilder.Labels(root).ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                ordered[i].Label.MoveTo(i);
            }

            var ids = ordered.Select(n => n.Label.Id).ToList();
            var saved = false;
            await RunAsync(async () =>
            {
                await _dispatcher.SendAsync(new ReorderLabelsCommand(ids));
                saved = true;
            });

            if (!saved)
            {
                // Show what is actually stored, keeping the error text of the failed save.
                var error = ErrorText;
                await RunAsync(ReloadAsync);
                ErrorText ??= error;
            }
        }
        finally
        {
            _isMoving = false;
        }
    }

    /// <summary>
    /// Remembers the folding of a node and of everything below it.
    /// </summary>
    /// <param name="node">The node.</param>
    private void Subscribe(LabelTreeNode node)
    {
        node.ExpandedChanged += OnExpandedChanged;
        foreach (var child in node.Children)
        {
            Subscribe(child);
        }
    }

    /// <summary>
    /// Remembers that the user folded or unfolded a node.
    /// </summary>
    /// <param name="sender">The node.</param>
    /// <param name="e">The event arguments.</param>
    private void OnExpandedChanged(object? sender, EventArgs e)
    {
        if (sender is not LabelTreeNode node)
        {
            return;
        }

        if (node.IsExpanded)
        {
            _collapsed.Remove(node.Path);
        }
        else
        {
            _collapsed.Add(node.Path);
        }
    }

    /// <summary>
    /// Runs an operation, clearing the previous error and turning failures into localized error text.
    /// </summary>
    /// <param name="action">The operation.</param>
    /// <returns>A task that completes when the operation has finished or failed.</returns>
    private async Task RunAsync(Func<Task> action)
    {
        ErrorText = null;
        try
        {
            await action();
        }
        catch (InvalidOperationException)
        {
            // The label commands signal a duplicate name this way; the exception text is English-only, so show localized text.
            ErrorText = _localizer["Labels_ErrorDuplicate"];
        }
        catch (ArgumentException)
        {
            // The domain rejects a blank or too long name or a malformed color.
            ErrorText = _localizer["Labels_ErrorInvalid"];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // This is the UI boundary: report storage failures to the user instead of crashing the dialog.
            ErrorText = _localizer.Format("Error_Format", _localizer["Labels_ErrorFailed"], ex.Message);
        }
    }
}
