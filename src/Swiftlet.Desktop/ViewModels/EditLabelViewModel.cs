using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Swiftlet.Desktop.Localization;
using Swiftlet.Domain.Labels;

namespace Swiftlet.Desktop.ViewModels;

/// <summary>
/// What the user entered in the label edit dialog.
/// </summary>
/// <param name="Name">The new name.</param>
/// <param name="Color">The new color as <c>#RRGGBB</c>; <see langword="null"/> when the dialog edited a group, which has no color.</param>
public sealed record LabelEdit(string Name, string? Color);

/// <summary>
/// The view model of the dialog that edits one label, or renames one group of the label tree.
/// </summary>
public sealed partial class EditLabelViewModel : ObservableObject
{
    /// <summary>
    /// Initializes a new instance of the <see cref="EditLabelViewModel"/> class.
    /// </summary>
    /// <param name="localizer">The localizer.</param>
    /// <param name="name">The current name, or the path of the group.</param>
    /// <param name="color">The current color as <c>#RRGGBB</c>; <see langword="null"/> to rename a group, which has no color.</param>
    public EditLabelViewModel(ILocalizer localizer, string name, string? color)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(name);
        Title = color is null ? localizer["LabelEdit_GroupTitle"] : localizer["LabelEdit_Title"];
        ShowColor = color is not null;
        Name = name;
        Color = color ?? LabelManagerViewModel.PresetColors[0];
        ColorOptions = LabelManagerViewModel.PresetColors.Contains(Color, StringComparer.OrdinalIgnoreCase)
            ? LabelManagerViewModel.PresetColors
            : [.. LabelManagerViewModel.PresetColors, Color];
    }

    /// <summary>
    /// Raised when the dialog should close.
    /// </summary>
    public event EventHandler? CloseRequested;

    /// <summary>
    /// Gets the window title.
    /// </summary>
    public string Title { get; }

    /// <summary>
    /// Gets a value indicating whether the color can be chosen; a group has none.
    /// </summary>
    public bool ShowColor { get; }

    /// <summary>
    /// Gets the colors offered: the presets plus the current color when it is not a preset.
    /// </summary>
    public IReadOnlyList<string> ColorOptions { get; }

    /// <summary>
    /// Gets or sets the name; a slash makes the part before it a parent.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string Name { get; set; }

    /// <summary>
    /// Gets or sets the color as <c>#RRGGBB</c>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Brush))]
    public partial string Color { get; set; }

    /// <summary>
    /// Gets the brush painting the color swatch; created on demand so view models stay creatable off the UI thread.
    /// </summary>
    public IBrush Brush => new SolidColorBrush(Avalonia.Media.Color.Parse(Color));

    /// <summary>
    /// Gets what the user saved, or <see langword="null"/> while the dialog was cancelled or is still open.
    /// </summary>
    public LabelEdit? Result { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the entered name is usable.
    /// </summary>
    private bool CanSave => !string.IsNullOrWhiteSpace(Name) && LabelPath.Normalize(Name).Length <= Label.MaxNameLength;

    /// <summary>
    /// Takes over the entered values and closes the dialog.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        Result = new LabelEdit(Name.Trim(), ShowColor ? Color : null);
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Closes the dialog without a result.
    /// </summary>
    [RelayCommand]
    private void Cancel()
    {
        Result = null;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
