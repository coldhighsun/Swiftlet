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
    /// The content of the "more" menu: the secondary actions, shown with the data context of the bar. A popup does not
    /// inherit it reliably, so it is handed over here.
    /// </summary>
    private readonly ContentControl _moreContent = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="ReaderActionBar"/> class.
    /// </summary>
    public ReaderActionBar()
    {
        InitializeComponent();
        _moreContent.Bind(ContentControl.ContentTemplateProperty, this.GetObservable(SecondaryTemplateProperty));
        ((Flyout)this.FindControl<Button>("ReaderMoreSecondary")!.Flyout!).Content = _moreContent;
    }

    /// <summary>
    /// Gets or sets the template of the actions that move into a menu when the header is narrow. It is used twice, inline
    /// and in the menu, so it must create its content anew each time.
    /// </summary>
    public IDataTemplate? SecondaryTemplate
    {
        get => GetValue(SecondaryTemplateProperty);
        set => SetValue(SecondaryTemplateProperty, value);
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _moreContent.Content = DataContext;
    }
}
