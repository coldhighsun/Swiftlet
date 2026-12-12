using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;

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
