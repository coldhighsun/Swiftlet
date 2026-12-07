using Avalonia.Controls;
using Swiftlet.Desktop.ViewModels.Settings;

namespace Swiftlet.Desktop.Views;

/// <summary>
/// The dialog that adds or changes one AI service.
/// </summary>
public partial class AiProfileWindow : Window
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AiProfileWindow"/> class.
    /// </summary>
    public AiProfileWindow()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        // Only a close by the user is held back: quitting the application and signing out must go through, and the view
        // model asks by itself before it closes the window programmatically.
        if (e is { CloseReason: WindowCloseReason.WindowClosing, IsProgrammatic: false }
            && DataContext is AiProfileViewModel { IsSaved: false, HasUnsavedChanges: true } viewModel)
        {
            e.Cancel = true;
            viewModel.CancelCommand.Execute(null);
        }

        base.OnClosing(e);
    }
}
