using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Avalonia.Styling;
using Swiftlet.Desktop.Hosting;
using Swiftlet.Desktop.Html;
using Swiftlet.Desktop.ViewModels.Compose;

namespace Swiftlet.Desktop.Controls;

/// <summary>
/// A small rich text editor: the platform web view showing an editable page of our own. Formatting commands change the
/// selected text at once, so the effect is visible while writing. Content flows out only when asked for
/// (<see cref="ReadAsync"/>); pasting and dropping accept plain text only.
/// </summary>
public sealed class HtmlEditorView : Border
{
    /// <summary>
    /// Identifies the <see cref="Request"/> property.
    /// </summary>
    public static readonly StyledProperty<HtmlEditorRequest?> RequestProperty =
        AvaloniaProperty.Register<HtmlEditorView, HtmlEditorRequest?>(nameof(Request));

    /// <summary>
    /// The editor page. The content goes in as the first child of the editable block; the page runs only its own script
    /// (no other source is allowed), and everything that is pasted or dropped is reduced to plain text.
    /// </summary>
    private const string PageTemplate =
        "<!DOCTYPE html><html{DARK}><head><meta charset=\"utf-8\">"
        + "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; img-src data:\">"
        + "<style>:root{--bg:#fff;--fg:#1f1f1f;--quote:#555;--rule:#c8c8c8;--code:#f0f0f0;--link:#0b57d0;color-scheme:light}"
        + "html.dark{--bg:#1e1e1e;--fg:#e6e6e6;--quote:#a8a8a8;--rule:#555;--code:#333;--link:#8ab4f8;color-scheme:dark}"
        + "html,body{margin:0;height:100%;background:var(--bg);color:var(--fg)}"
        + "body{font:14px/1.5 'Segoe UI','PingFang SC','Microsoft YaHei UI',sans-serif}"
        + "#e{box-sizing:border-box;min-height:100%;padding:8px;outline:none;word-wrap:break-word;white-space:pre-wrap}"
        + "blockquote{margin:.5em 0;padding-left:.8em;border-left:3px solid var(--rule);color:var(--quote)}"
        + "code{font-family:Consolas,Menlo,monospace;background:var(--code);padding:0 3px;border-radius:3px}"
        + "a{color:var(--link)}</style></head><body><div id=\"e\" contenteditable=\"true\">{CONTENT}</div><script>"
        + "var e=document.getElementById('e');"
        + "e.addEventListener('paste',function(v){v.preventDefault();var t=(v.clipboardData||window.clipboardData).getData('text/plain');document.execCommand('insertText',false,t);});"
        + "document.addEventListener('dragover',function(v){v.preventDefault();});"
        + "document.addEventListener('drop',function(v){v.preventDefault();});"
        + "var OK={B:1,STRONG:1,I:1,EM:1,U:1,UL:1,OL:1,LI:1,BLOCKQUOTE:1,CODE:1,BR:1,DIV:1,P:1};"
        + "function clean(n){var c=n.firstChild;while(c){var x=c.nextSibling;if(c.nodeType===1&&(c.tagName==='SCRIPT'||c.tagName==='STYLE')){n.removeChild(c);}"
        + "else if(c.nodeType===1){clean(c);"
        + "if(!OK[c.tagName]){while(c.firstChild){n.insertBefore(c.firstChild,c);}n.removeChild(c);}"
        + "else{while(c.attributes.length){c.removeAttribute(c.attributes[0].name);}}}"
        + "else if(c.nodeType!==3){n.removeChild(c);}c=x;}}"
        + "function lines(n){var out=[],cur=null;"
        + "function put(t){if(cur===null){cur='';}cur+=t;}"
        + "function brk(){out.push(cur===null?'':cur);cur=null;}"
        + "function close(){if(cur!==null){out.push(cur);cur=null;}}"
        + "for(var c=n.firstChild;c;c=c.nextSibling){"
        + "if(c.nodeType===3){put(c.nodeValue.replace(/\\u00a0/g,' '));continue;}"
        + "var t=c.tagName,k;"
        + "if(t==='BR'){brk();}"
        + "else if(t==='BLOCKQUOTE'){close();var q=lines(c);for(k=0;k<q.length;k++){out.push(q[k]===''?'>':'> '+q[k]);}}"
        + "else if(t==='UL'||t==='OL'){close();var i=0;for(var li=c.firstChild;li;li=li.nextSibling){"
        + "if(li.tagName!=='LI'){continue;}i++;var m=lines(li);if(!m.length){m=[''];}"
        + "for(k=0;k<m.length;k++){out.push((k===0?(t==='OL'?i+'. ':'- '):'  ')+m[k]);}}}"
        + "else if(t==='DIV'||t==='P'||t==='LI'){close();var d=lines(c);for(k=0;k<d.length;k++){out.push(d[k]);}}"
        + "else{var r=lines(c);for(k=0;k<r.length;k++){if(k>0){brk();}put(r[k]);}}}"
        + "close();return out;}"
        + "function swiftletRead(){var c=e.cloneNode(true);clean(c);return JSON.stringify({html:c.innerHTML,text:lines(c).join('\\n')});}"
        + "function swiftletExec(c){e.focus();"
        + "if(c==='quote'){var q=document.queryCommandValue('formatBlock').toLowerCase()==='blockquote';document.execCommand('formatBlock',false,q?'div':'blockquote');}"
        + "else if(c==='code'){var s=String(window.getSelection());if(s){document.execCommand('insertHTML',false,'<code>'+s.replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;')+'</code>');}}"
        + "else{document.execCommand(c,false,null);}}"
        + "e.focus();</script></body></html>";

    /// <summary>
    /// The page color of the light editor.
    /// </summary>
    private static readonly IBrush LightBrush = new ImmutableSolidColorBrush(Color.Parse("#ffffff"));

    /// <summary>
    /// The page color of the dark editor; it matches <c>--bg</c> of the page.
    /// </summary>
    private static readonly IBrush DarkBrush = new ImmutableSolidColorBrush(Color.Parse("#1e1e1e"));

    /// <summary>
    /// The embedded web view.
    /// </summary>
    private readonly NativeWebView _webView;

    /// <summary>
    /// Whether the platform adapter behind the web view exists, so a page can be loaded.
    /// </summary>
    private bool _adapterReady;

    /// <summary>
    /// The request the page was loaded for, so the same request does not reload the page and lose what was typed.
    /// </summary>
    private HtmlEditorRequest? _loadedRequest;

    /// <summary>
    /// Whether the page of <see cref="_loadedRequest"/> has finished loading, so scripts can run.
    /// </summary>
    private bool _pageReady;

    /// <summary>
    /// Whether a page load was started whose navigation to the adapter's base address (macOS) has not been seen yet.
    /// </summary>
    private bool _loadPending;

    /// <summary>
    /// Whether what was typed is gone because the web view was destroyed after it had been loaded.
    /// </summary>
    private bool _contentLost;

    /// <summary>
    /// Initializes static members of the <see cref="HtmlEditorView"/> class.
    /// </summary>
    static HtmlEditorView()
    {
        RequestProperty.Changed.AddClassHandler<HtmlEditorView>((view, _) =>
        {
            view._contentLost = false;
            view.LoadPage();
        });
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="HtmlEditorView"/> class.
    /// </summary>
    public HtmlEditorView()
    {
        Background = LightBrush;
        _webView = new NativeWebView { Background = LightBrush };
        _webView.EnvironmentRequested += OnEnvironmentRequested;
        _webView.AdapterCreated += OnAdapterCreated;
        _webView.AdapterDestroyed += OnAdapterDestroyed;
        _webView.NavigationStarted += OnNavigationStarted;
        _webView.NavigationCompleted += OnNavigationCompleted;
        _webView.NewWindowRequested += OnNewWindowRequested;
        Child = _webView;
        ActualThemeVariantChanged += (_, _) => UpdateTheme();
        UpdateTheme();
    }

    /// <summary>
    /// Gets a value indicating whether the editor is drawn dark, which it is while the application theme is dark.
    /// </summary>
    public bool IsDark { get; private set; }

    /// <summary>
    /// Gets or sets the content the editor starts with. A new request replaces what is in the editor, even when its HTML
    /// is the same.
    /// </summary>
    public HtmlEditorRequest? Request
    {
        get => GetValue(RequestProperty);
        set => SetValue(RequestProperty, value);
    }

    /// <summary>
    /// Builds the editor page around a content fragment. The colors belong to the page only; what is sent to the
    /// recipients is the content of the editable block, which carries none.
    /// </summary>
    /// <param name="html">The HTML fragment to edit.</param>
    /// <param name="dark">Whether the page uses the dark colors.</param>
    /// <returns>A complete HTML document.</returns>
    internal static string BuildPage(string? html, bool dark = false)
    {
        return PageTemplate
            .Replace("{DARK}", dark ? " class=\"dark\"" : string.Empty, StringComparison.Ordinal)
            .Replace("{CONTENT}", html ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>
    /// Builds the script that switches the colors of the loaded page, which keeps what is being edited.
    /// </summary>
    /// <param name="dark">Whether the page uses the dark colors.</param>
    /// <returns>The script.</returns>
    internal static string BuildThemeScript(bool dark)
    {
        return $"document.documentElement.classList.toggle('dark',{(dark ? "true" : "false")});";
    }

    /// <summary>
    /// Builds the script that runs a formatting command on the selection.
    /// </summary>
    /// <param name="command">The command: <c>bold</c>, <c>italic</c>, <c>insertUnorderedList</c>, <c>insertOrderedList</c>,
    /// <c>quote</c> or <c>code</c>.</param>
    /// <returns>The script.</returns>
    internal static string BuildCommandScript(string command)
    {
        return $"swiftletExec({JsonSerializer.Serialize(command)});";
    }

    /// <summary>
    /// Reads what is in the editor: the sanitized HTML and its plain text.
    /// </summary>
    /// <returns>The content, or <see langword="null"/> when the page is not loaded (yet), so the content has not been
    /// edited and is still the one that was requested.</returns>
    /// <exception cref="InvalidOperationException">What was typed is gone, or the page gave no usable answer.</exception>
    public async Task<HtmlEditorContent?> ReadAsync()
    {
        if (_contentLost)
        {
            throw new InvalidOperationException("The content of the editor was lost when its web view was destroyed.");
        }

        if (!_adapterReady || !_pageReady)
        {
            return null;
        }

        var raw = await _webView.InvokeScript("swiftletRead()");
        return HtmlEditorContent.Parse(raw)
            ?? throw new InvalidOperationException("The editor page gave no usable answer.");
    }

    /// <summary>
    /// Runs a formatting command on the selected text and gives the editor the focus. A command that cannot run is
    /// dropped, because formatting is a convenience and callers are event handlers.
    /// </summary>
    /// <param name="command">The command; see <see cref="BuildCommandScript"/>.</param>
    /// <returns>A task that completes when the command has run.</returns>
    public async Task ExecuteAsync(string command)
    {
        if (!_adapterReady || !_pageReady)
        {
            return;
        }

        try
        {
            _webView.Focus();
            await _webView.InvokeScript(BuildCommandScript(command));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The web view is going away or the page is reloading; nothing was changed that the user could lose.
        }
    }

    /// <summary>
    /// Follows the application theme: paints the surroundings like the page, and switches the colors of a loaded page
    /// without reloading it.
    /// </summary>
    private void UpdateTheme()
    {
        IsDark = ActualThemeVariant == ThemeVariant.Dark;
        var brush = IsDark ? DarkBrush : LightBrush;
        Background = brush;
        _webView.Background = brush;
        if (_adapterReady && _pageReady)
        {
            _ = ApplyThemeScriptAsync(IsDark);
        }
    }

    /// <summary>
    /// Switches the colors of the loaded page. A failure is dropped: a page that is reloading is built with the
    /// current colors anyway, and the load that finishes later applies them again.
    /// </summary>
    /// <param name="dark">Whether the page uses the dark colors.</param>
    /// <returns>A task that completes when the script has run.</returns>
    private async Task ApplyThemeScriptAsync(bool dark)
    {
        try
        {
            await _webView.InvokeScript(BuildThemeScript(dark));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The web view is going away or the page is reloading; see the summary.
        }
    }

    /// <summary>
    /// Loads the page once the platform adapter exists, and again when a new request arrives.
    /// </summary>
    private void LoadPage()
    {
        var request = Request;
        if (!_adapterReady || request is null || ReferenceEquals(request, _loadedRequest))
        {
            return;
        }

        _loadedRequest = request;
        _pageReady = false;
        _loadPending = true;
        _webView.NavigateToString(BuildPage(request.Html, IsDark), null);
    }

    /// <summary>
    /// Loads the page as soon as the platform web view exists.
    /// </summary>
    /// <param name="sender">The web view.</param>
    /// <param name="e">The adapter details.</param>
    private void OnAdapterCreated(object? sender, WebViewAdapterEventArgs e)
    {
        _adapterReady = true;
        LoadPage();
    }

    /// <summary>
    /// Remembers that nothing can be loaded and that the page has to be loaded again.
    /// </summary>
    /// <param name="sender">The web view.</param>
    /// <param name="e">The adapter details.</param>
    private void OnAdapterDestroyed(object? sender, WebViewAdapterEventArgs e)
    {
        // A page that had been loaded may hold text the user typed, which is gone with the web view.
        _contentLost |= _pageReady;
        _adapterReady = false;
        _pageReady = false;
        _loadedRequest = null;
    }

    /// <summary>
    /// Sets the command line of the browser, as for the mail view.
    /// </summary>
    /// <param name="sender">The web view.</param>
    /// <param name="e">The settings of the browser about to be created.</param>
    private void OnEnvironmentRequested(object? sender, WebViewEnvironmentRequestedEventArgs e)
    {
        if (e is WindowsWebView2EnvironmentRequestedEventArgs windows)
        {
            windows.AdditionalBrowserArguments =
                HtmlBodyView.BrowserArguments(windows.AdditionalBrowserArguments, HardwareRendering.IsEnabled);
        }
    }

    /// <summary>
    /// Keeps the editor on its page: web and mail links are never followed from inside it.
    /// </summary>
    /// <param name="sender">The web view.</param>
    /// <param name="e">The navigation details.</param>
    private void OnNavigationStarted(object? sender, WebViewNavigationStartingEventArgs e)
    {
        if (!HtmlMailDocument.IsOwnNavigation(e.Request, OperatingSystem.IsMacOS(), ref _loadPending)
            && HtmlMailDocument.IsExternalLink(e.Request))
        {
            e.Cancel = true;
        }
    }

    /// <summary>
    /// Marks the page as ready for scripts, and applies the theme that may have changed while it was loading.
    /// </summary>
    /// <param name="sender">The web view.</param>
    /// <param name="e">The navigation details.</param>
    private void OnNavigationCompleted(object? sender, WebViewNavigationCompletedEventArgs e)
    {
        _loadPending = false;
        _pageReady = true;
        UpdateTheme();
    }

    /// <summary>
    /// Refuses windows opened from the page.
    /// </summary>
    /// <param name="sender">The web view.</param>
    /// <param name="e">The request details.</param>
    private void OnNewWindowRequested(object? sender, WebViewNewWindowRequestedEventArgs e)
    {
        e.Handled = true;
    }
}
