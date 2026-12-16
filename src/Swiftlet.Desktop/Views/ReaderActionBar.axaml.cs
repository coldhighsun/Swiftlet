using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Swiftlet.Desktop.Views;

/// <summary>
/// The floating message action bar shared by the reading pane and the message window: a handle at rest, the actions while
/// the pointer rests on it. Its data context is the view model that provides the actions.
/// </summary>
public partial class ReaderActionBar : UserControl
{
    /// <summary>
    /// Identifies the <see cref="SecondaryTemplate"/> property.
    /// </summary>
    public static readonly StyledProperty<IDataTemplate?> SecondaryTemplateProperty =
        AvaloniaProperty.Register<ReaderActionBar, IDataTemplate?>(nameof(SecondaryTemplate));

    /// <summary>
    /// Initializes a new instance of the <see cref="ReaderActionBar"/> class.
    /// </summary>
    public ReaderActionBar()
    {
        InitializeComponent();
        Handle.GotFocus += OnHandleGotFocus;
    }

    /// <summary>
    /// Moves the keyboard focus on to the first action when it arrives at the handle: the handle folds away as the bar
    /// expands, so the focus would be lost with it.
    /// </summary>
    /// <param name="sender">The handle.</param>
    /// <param name="e">The event arguments.</param>
    private void OnHandleGotFocus(object? sender, FocusChangedEventArgs e)
    {
        // The pointer expands the bar by itself; only the keyboard needs the move.
        if (e.NavigationMethod is not (NavigationMethod.Tab or NavigationMethod.Directional))
        {
            return;
        }

        // The actions are shown by styles once the bar is expanded, so they can take the focus only after that.
        Dispatcher.UIThread.Post(
            () =>
            {
                var first = ActionContent.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && b.IsEnabled);
                first?.Focus(NavigationMethod.Tab);
            },
            DispatcherPriority.Background);
    }

    /// <summary>
    /// Gets or sets the template of the actions that follow the shared primary ones; they differ between the reading pane
    /// and the message window.
    /// </summary>
    public IDataTemplate? SecondaryTemplate
    {
        get => GetValue(SecondaryTemplateProperty);
        set => SetValue(SecondaryTemplateProperty, value);
    }
}
