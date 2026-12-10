using System.Windows.Input;
using Avalonia.Media;
using Swiftlet.Domain.Labels;

namespace Swiftlet.Desktop.ViewModels.Main;

/// <summary>
/// An entry of the "Labels" submenu of the message context menu: either one label, ticked when every selected message
/// carries it, or the entry that opens the label manager.
/// </summary>
public sealed class LabelTargetViewModel : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LabelTargetViewModel"/> class for a label.
    /// </summary>
    /// <param name="label">The label.</param>
    /// <param name="isAssigned">Whether every selected message carries the label.</param>
    /// <param name="command">The command applying the label to the selection; it receives this entry as parameter.</param>
    public LabelTargetViewModel(Label label, bool isAssigned, ICommand command)
    {
        ArgumentNullException.ThrowIfNull(label);
        Label = label;
        IsAssigned = isAssigned;
        Command = command;
        Name = label.Name;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="LabelTargetViewModel"/> class for the entry that opens the label manager.
    /// </summary>
    /// <param name="name">The text of the entry.</param>
    /// <param name="command">The command opening the label manager.</param>
    public LabelTargetViewModel(string name, ICommand command)
    {
        Name = name;
        Command = command;
    }

    /// <summary>
    /// Gets the label; <see langword="null"/> for the entry that opens the label manager.
    /// </summary>
    public Label? Label { get; }

    /// <summary>
    /// Gets a value indicating whether this entry opens the label manager instead of choosing a label.
    /// </summary>
    public bool IsManage => Label is null;

    /// <summary>
    /// Gets how the menu entry is drawn: with a check mark for a label, plain for the entry opening the label manager.
    /// </summary>
    public Avalonia.Controls.MenuItemToggleType ToggleType =>
        IsManage ? Avalonia.Controls.MenuItemToggleType.None : Avalonia.Controls.MenuItemToggleType.CheckBox;

    /// <summary>
    /// Gets or sets a value indicating whether every selected message carries the label. It starts as the state when the
    /// menu was opened and is updated after each click, because the menu stays open for further choices.
    /// </summary>
    public bool IsAssigned
    {
        get;
        set => SetProperty(ref field, value);
    }

    /// <summary>
    /// Gets the command run when the entry is clicked; it receives this entry as parameter.
    /// </summary>
    public ICommand Command { get; }

    /// <summary>
    /// Gets the text of the entry.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the brush painting the label color; created on first use so view models stay creatable off the UI thread.
    /// </summary>
    public IBrush Brush => field ??= Label is null ? Brushes.Transparent : new SolidColorBrush(Avalonia.Media.Color.Parse(Label.Color));
}
