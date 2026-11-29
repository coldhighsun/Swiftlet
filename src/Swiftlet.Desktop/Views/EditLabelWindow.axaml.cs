using Avalonia.Controls;

namespace Swiftlet.Desktop.Views;

/// <summary>
/// The dialog that edits one label or renames one group of the label tree.
/// </summary>
public partial class EditLabelWindow : Window
{
    /// <summary>
    /// Initializes a new instance of the <see cref="EditLabelWindow"/> class.
    /// </summary>
    public EditLabelWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            var box = this.FindControl<TextBox>("NameBox");
            box?.Focus();
            box?.SelectAll();
        };
    }
}
