using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Swiftlet.Desktop.Hosting;
using Swiftlet.Desktop.Html;

namespace Swiftlet.Desktop.Controls;

/// <summary>
/// Shows a prepared HTML mail document (see <see cref="HtmlMailDocument"/>) in the platform web view. Navigation
/// away from the document is blocked; web and mail links open in the system's default handler instead.
/// </summary>
public sealed class HtmlBodyView : Border
{
    /// <summary>
    /// Identifies the <see cref="Document"/> property.
    /// </summary>
    public static readonly StyledProperty<string?> DocumentProperty =
        AvaloniaProperty.Register<HtmlBodyView, string?>(nameof(Document));

    /// <summary>
    /// Identifies the <see cref="IsDark"/> property.
    /// </summary>
    public static readonly StyledProperty<bool> IsDarkProperty =
        AvaloniaProperty.Register<HtmlBodyView, bool>(nameof(IsDark));

    /// <summary>
    /// Identifies the inherited attached property that makes every view below an element give up its web view.
    /// </summary>
    public static readonly AttachedProperty<bool> IsReleasedProperty =
        AvaloniaProperty.RegisterAttached<HtmlBodyView, Control, bool>("IsReleased", inherits: true);

    /// <summary>
    /// The browser switch that makes pages prefer light colors (1 is "light"). A mail is drawn light, also when it is
    /// inverted for a dark view afterwards, and without it a dark system theme paints the page black between two
    /// documents.
    /// </summary>
    private const string PreferLightColorsArgument = "--blink-settings=preferredColorScheme=1";

    /// <summary>
    /// The empty page that replaces the previous message while there is none to show.
    /// </summary>
    private static readonly string BlankDocument = HtmlMailDocument.Build(string.Empty);

    /// <summary>
    /// The empty page of a dark view.
    /// </summary>
    private static readonly string DarkBlankDocument = HtmlMailDocument.Build(string.Empty, dark: true);

    /// <summary>
    /// What shows through where a dark page is not painted yet.
    /// </summary>
    private static readonly IBrush DarkBrush = new ImmutableSolidColorBrush(Color.Parse(HtmlMailDocument.DarkPageColor));

    /// <summary>
    /// The embedded web view, or <see langword="null"/> while it is released.
    /// </summary>
    private NativeWebView? _webView;

    /// <summary>
    /// Whether the platform adapter behind the web view exists, so documents can be loaded.
    /// </summary>
    private bool _adapterReady;

    /// <summary>
    /// The document last handed to the web view; an identical document is not loaded again, which would make the page flash.
    /// </summary>
    private string? _loadedDocument;

    /// <summary>
    /// Whether a document load was started whose navigation to the adapter's base address (macOS) has not been seen yet.
    /// </summary>
    private bool _loadPending;

    /// <summary>
    /// Initializes static members of the <see cref="HtmlBodyView"/> class.
    /// </summary>
    static HtmlBodyView()
    {
        DocumentProperty.Changed.AddClassHandler<HtmlBodyView>((view, _) => view.LoadDocument());
        IsReleasedProperty.Changed.AddClassHandler<HtmlBodyView>((view, _) => view.UpdateWebView());
        IsDarkProperty.Changed.AddClassHandler<HtmlBodyView>((view, _) => view.UpdateColors());
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="HtmlBodyView"/> class.
    /// </summary>
    public HtmlBodyView()
    {
        UpdateColors();
        UpdateWebView();
    }

    /// <summary>
    /// Gets or sets a value indicating whether the document is a dark one, which decides what shows around it.
    /// </summary>
    public bool IsDark
    {
        get => GetValue(IsDarkProperty);
        set => SetValue(IsDarkProperty, value);
    }

    /// <summary>
    /// Gets the color of the page for the current mode.
    /// </summary>
    private IBrush PageBrush => IsDark ? DarkBrush : Brushes.White;

    /// <summary>
    /// Paints the surroundings like the page. The area a resized web view has not painted yet shows them.
    /// </summary>
    private void UpdateColors()
    {
        Background = PageBrush;
        _webView?.Background = PageBrush;

        // Without a document the loaded page is the blank one, which has to change with the mode.
        LoadDocument();
    }

    /// <summary>
    /// Gets a value indicating whether a web view exists at the moment.
    /// </summary>
    internal bool HasWebView => _webView is not null;

    /// <summary>
    /// Releases the web views below an element, which ends the browser processes behind them, or creates them again.
    /// </summary>
    /// <param name="element">The element, usually a window.</param>
    /// <param name="value">Whether the web views are released.</param>
    public static void SetIsReleased(Control element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IsReleasedProperty, value);
    }

    /// <summary>
    /// Gets or sets the complete HTML document to display.
    /// </summary>
    public string? Document
    {
        get => GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }

    /// <summary>
    /// Creates or drops the web view, following <see cref="IsReleasedProperty"/>.
    /// </summary>
    private void UpdateWebView()
    {
        var released = GetValue(IsReleasedProperty);
        if (!released && _webView is null)
        {
            // Shows through while a page is not painted yet; unset, it follows the window, which may be dark.
            var webView = new NativeWebView { Background = PageBrush };
            webView.EnvironmentRequested += OnEnvironmentRequested;
            webView.AdapterCreated += OnAdapterCreated;
            webView.AdapterDestroyed += OnAdapterDestroyed;
            webView.NavigationStarted += OnNavigationStarted;
            webView.NavigationCompleted += OnNavigationCompleted;
            webView.NewWindowRequested += OnNewWindowRequested;
            _webView = webView;
            Child = webView;
        }
        else if (released && _webView is { } webView)
        {
            webView.EnvironmentRequested -= OnEnvironmentRequested;
            webView.AdapterCreated -= OnAdapterCreated;
            webView.AdapterDestroyed -= OnAdapterDestroyed;
            webView.NavigationStarted -= OnNavigationStarted;
            webView.NavigationCompleted -= OnNavigationCompleted;
            webView.NewWindowRequested -= OnNewWindowRequested;
            _webView = null;
            _adapterReady = false;
            _loadedDocument = null;

            // Leaving the visual tree makes the control destroy its platform web view.
            Child = null;
        }
    }

    /// <summary>
    /// Shows the current document as soon as the platform web view exists.
    /// </summary>
    /// <param name="sender">The web view.</param>
    /// <param name="e">The adapter details.</param>
    private void OnAdapterCreated(object? sender, WebViewAdapterEventArgs e)
    {
        _adapterReady = true;
        LoadDocument();
    }

    /// <summary>
    /// Remembers that nothing can be loaded and that the document has to be loaded again.
    /// </summary>
    /// <param name="sender">The web view.</param>
    /// <param name="e">The adapter details.</param>
    private void OnAdapterDestroyed(object? sender, WebViewAdapterEventArgs e)
    {
        _adapterReady = false;
        _loadedDocument = null;
    }

    /// <summary>
    /// Builds the extra command line of the Windows web view.
    /// </summary>
    /// <param name="current">The arguments already requested, if any.</param>
    /// <param name="hardwareRendering">Whether the graphics card may be used.</param>
    /// <returns>The arguments to use.</returns>
    internal static string BrowserArguments(string? current, bool hardwareRendering)
    {
        var arguments = string.IsNullOrWhiteSpace(current) ? PreferLightColorsArgument : $"{current} {PreferLightColorsArgument}";
        return HardwareRendering.BrowserArguments(arguments, hardwareRendering)!;
    }

    /// <summary>
    /// Sets the command line of the browser: light colors, and no graphics card when hardware rendering is switched off
    /// (Windows only; no such switches are passed to the web views of the other platforms).
    /// </summary>
    /// <param name="sender">The web view.</param>
    /// <param name="e">The settings of the browser about to be created.</param>
    private void OnEnvironmentRequested(object? sender, WebViewEnvironmentRequestedEventArgs e)
    {
        if (e is WindowsWebView2EnvironmentRequestedEventArgs windows)
        {
            windows.AdditionalBrowserArguments =
                BrowserArguments(windows.AdditionalBrowserArguments, HardwareRendering.IsEnabled);
        }
    }

    /// <summary>
    /// Decides what the web view has to load. Without a document the previous one is replaced by an empty page,
    /// because a hidden web view keeps its page and would show it for a moment when it appears with the next one.
    /// </summary>
    /// <param name="document">The document to show, if any.</param>
    /// <param name="loaded">The document the web view holds, if any.</param>
    /// <param name="dark">Whether an empty page has to be a dark one.</param>
    /// <returns>The document to load, or <see langword="null"/> when nothing has to be loaded.</returns>
    internal static string? NextDocument(string? document, string? loaded, bool dark = false)
    {
        var target = document ?? (loaded is null ? null : dark ? DarkBlankDocument : BlankDocument);
        return string.Equals(target, loaded, StringComparison.Ordinal) ? null : target;
    }

    /// <summary>
    /// Loads the current document into the web view once the platform adapter is available.
    /// </summary>
    private void LoadDocument()
    {
        if (_adapterReady && _webView is { } webView && NextDocument(Document, _loadedDocument, IsDark) is { } document)
        {
            _loadedDocument = document;
            _loadPending = true;
            webView.NavigateToString(document, null);
        }
    }

    /// <summary>
    /// Blocks navigation to web and mail links (opening them externally) and to every other protocol; only the document load itself and in-page anchors proceed.
    /// </summary>
    /// <param name="sender">The web view.</param>
    /// <param name="e">The navigation details.</param>
    private void OnNavigationStarted(object? sender, WebViewNavigationStartingEventArgs e)
    {
        if (HtmlMailDocument.IsOwnNavigation(e.Request, OperatingSystem.IsMacOS(), ref _loadPending))
        {
            return;
        }

        if (HtmlMailDocument.IsExternalLink(e.Request))
        {
            e.Cancel = true;
            OpenExternally(e.Request);
        }
        else if (HtmlMailDocument.IsForeignNavigation(e.Request))
        {
            // file:, ftp: and application protocols never load inside the mail view and are not handed to the system either.
            e.Cancel = true;
        }
    }

    /// <summary>
    /// Ends the wait for the adapter's own navigation once the load is over, so a later link is never mistaken for it.
    /// </summary>
    /// <param name="sender">The web view.</param>
    /// <param name="e">The navigation details.</param>
    private void OnNavigationCompleted(object? sender, WebViewNavigationCompletedEventArgs e)
    {
        _loadPending = false;
    }

    /// <summary>
    /// Opens links that ask for a new window in the system browser instead of a new web view window.
    /// </summary>
    /// <param name="sender">The web view.</param>
    /// <param name="e">The request details.</param>
    private void OnNewWindowRequested(object? sender, WebViewNewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (HtmlMailDocument.IsExternalLink(e.Request))
        {
            OpenExternally(e.Request);
        }
    }

    /// <summary>
    /// Hands a link to the operating system.
    /// </summary>
    /// <param name="uri">The link.</param>
    private async void OpenExternally(Uri uri)
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        try
        {
            await topLevel.Launcher.LaunchUriAsync(uri);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // No program for the link or the system refused: nothing the view can do, and an exception escaping an
            // async void method would end the application.
            Trace.TraceWarning($"Opening a mail link failed: {ex.GetType().Name}");
        }
    }
}
