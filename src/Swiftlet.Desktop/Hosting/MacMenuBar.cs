using Avalonia.Controls;
using Avalonia.Input;
using Microsoft.Extensions.Logging;
using Swiftlet.Desktop.Services;
using Swiftlet.Desktop.Localization;
using Swiftlet.Desktop.ViewModels.Main;
using Swiftlet.Desktop.ViewModels.Settings;

namespace Swiftlet.Desktop.Hosting;

/// <summary>
/// The menu bar at the top of the screen on macOS, built from native menus. Other platforms show nothing of it.
/// </summary>
public sealed class MacMenuBar : IDisposable
{
    /// <summary>
    /// The application the menu belongs to.
    /// </summary>
    private readonly Avalonia.Application _application;

    /// <summary>
    /// The main window's view model, which owns the mail commands.
    /// </summary>
    private readonly MainWindowViewModel _main;

    /// <summary>
    /// The localizer.
    /// </summary>
    private readonly ILocalizer _localizer;

    /// <summary>
    /// Opens folders in the file manager.
    /// </summary>
    private readonly IDialogService _dialogs;

    /// <summary>
    /// The folders of the application's data.
    /// </summary>
    private readonly AppPaths _paths;

    /// <summary>
    /// Puts the cursor into the search box.
    /// </summary>
    private readonly Action _focusSearch;

    /// <summary>
    /// Opens an address in the system browser.
    /// </summary>
    private readonly Func<Uri, Task> _openUri;

    /// <summary>
    /// Records links and folders that could not be opened; optional.
    /// </summary>
    private readonly ILogger<MacMenuBar>? _logger;

    /// <summary>
    /// The entries that need the search box, which enable and disable with the page that is shown.
    /// </summary>
    private readonly List<ActionCommand> _searchCommands = [];

    /// <summary>
    /// The menu items whose text follows the language, with the way to read that text.
    /// </summary>
    private readonly List<(NativeMenuItem Item, Func<string> Text)> _items = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="MacMenuBar"/> class and installs the menu.
    /// </summary>
    /// <param name="application">The running application.</param>
    /// <param name="main">The main window's view model.</param>
    /// <param name="localizer">The localizer.</param>
    /// <param name="dialogs">Opens folders in the file manager.</param>
    /// <param name="paths">The folders of the application's data.</param>
    /// <param name="focusSearch">Puts the cursor into the search box.</param>
    /// <param name="openUri">Opens an address in the system browser.</param>
    /// <param name="window">The main window, which gets the menus of the window; optional.</param>
    /// <param name="logger">Records links and folders that could not be opened; optional.</param>
    public MacMenuBar(
        Avalonia.Application application,
        MainWindowViewModel main,
        ILocalizer localizer,
        IDialogService dialogs,
        AppPaths paths,
        Action focusSearch,
        Func<Uri, Task> openUri,
        Window? window = null,
        ILogger<MacMenuBar>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(dialogs);
        ArgumentNullException.ThrowIfNull(paths);
        _application = application;
        _main = main;
        _localizer = localizer;
        _dialogs = dialogs;
        _paths = paths;
        _focusSearch = focusSearch;
        _openUri = openUri;

        _logger = logger;

        // The application menu is installed earlier (see MacApplicationMenu), because it is not exported again once set.
        if (window is not null)
        {
            WindowMenu = Build();
            NativeMenu.SetMenu(window, WindowMenu);
        }

        main.PropertyChanged += OnMainPropertyChanged;
        localizer.LanguageChanged += OnLanguageChanged;
    }

    /// <summary>
    /// Gets the menus of the main window, or <see langword="null"/> when there was no window.
    /// </summary>
    internal NativeMenu? WindowMenu { get; }

    /// <summary>
    /// Stops following the language and the pages. The menus stay with the window, which ends with the program.
    /// </summary>
    public void Dispose()
    {
        _localizer.LanguageChanged -= OnLanguageChanged;
        _main.PropertyChanged -= OnMainPropertyChanged;
    }

    /// <summary>
    /// Builds the menus of the main window: File, Message, View, Window and Help.
    /// </summary>
    /// <returns>The menu.</returns>
    private NativeMenu Build()
    {
        var menu = new NativeMenu();

        menu.Items.Add(Submenu(
            () => _localizer["Menu_File"],
            Item(() => _localizer["Menu_Compose"], _main.ComposeCommand, new KeyGesture(Key.N, KeyModifiers.Meta)),
            Item(() => _localizer["Menu_AddAccount"], _main.AddAccountCommand, null),
            Item(() => _localizer["Menu_Contacts"], _main.OpenContactsCommand, new KeyGesture(Key.B, KeyModifiers.Meta | KeyModifiers.Shift)),
            Item(() => _localizer["Menu_ManageLabels"], _main.ManageLabelsCommand, null),
            new NativeMenuItemSeparator(),
            Item(() => _localizer["Tray_SyncAll"], _main.SyncCommand, new KeyGesture(Key.R, KeyModifiers.Meta | KeyModifiers.Shift)),
            new NativeMenuItemSeparator(),
            Item(() => _localizer["Menu_CloseWindow"], new ActionCommand(() => MacWindowActions.CloseActive(_application)), new KeyGesture(Key.W, KeyModifiers.Meta))));

        menu.Items.Add(Submenu(
            () => _localizer["Menu_Mail"],
            Item(() => _localizer["Menu_Reply"], _main.ReplyCommand, new KeyGesture(Key.R, KeyModifiers.Meta)),
            Item(() => _localizer["Menu_Forward"], _main.ForwardCommand, new KeyGesture(Key.F, KeyModifiers.Meta | KeyModifiers.Shift)),
            new NativeMenuItemSeparator(),
            Item(() => _localizer["Menu_Star"], _main.ToggleFlagCommand, new KeyGesture(Key.L, KeyModifiers.Meta | KeyModifiers.Shift)),
            Item(() => _localizer["Menu_Message_MarkUnread"], _main.MarkSelectedUnreadCommand, new KeyGesture(Key.U, KeyModifiers.Meta | KeyModifiers.Shift)),
            new NativeMenuItemSeparator(),
            Item(() => _localizer["Menu_Archive"], _main.ArchiveSelectedCommand, new KeyGesture(Key.E, KeyModifiers.Meta | KeyModifiers.Control)),
            // No shortcut: Cmd+Backspace is "delete to the start of the line" in a text box, but a menu key equivalent is handled
            // before the focused control and would delete the selected messages instead. The Delete / Backspace key of the list
            // does the same without the menu.
            Item(() => _localizer["Menu_Delete"], _main.DeleteSelectedCommand, null),
            new NativeMenuItemSeparator(),
            Item(() => _localizer["Menu_Message_Classify"], _main.ClassifySelectedCommand, null)));

        menu.Items.Add(Submenu(
            () => _localizer["Menu_View"],
            Item(() => _localizer["Menu_Refresh"], _main.RefreshCommand, new KeyGesture(Key.R, KeyModifiers.Meta | KeyModifiers.Alt)),
            Item(() => _localizer["Menu_Search"], SearchCommand(_focusSearch), new KeyGesture(Key.F, KeyModifiers.Meta)),
            Item(() => _localizer["Menu_ToggleFilter"], SearchCommand(ToggleFilter), new KeyGesture(Key.F, KeyModifiers.Meta | KeyModifiers.Alt))));

        menu.Items.Add(Submenu(
            () => _localizer["Menu_Window"],
            Item(() => _localizer["Menu_Minimize"], new ActionCommand(() => MacWindowActions.MinimizeActive(_application)), new KeyGesture(Key.M, KeyModifiers.Meta))));

        menu.Items.Add(Submenu(
            () => _localizer["Menu_Help"],
            Item(() => _localizer["About_Homepage"], new ActionCommand(() => Run(() => _openUri(AboutViewModel.HomeUri))), null),
            Item(() => _localizer["About_ReportIssue"], new ActionCommand(() => Run(() => _openUri(AboutViewModel.IssuesUri))), null),
            new NativeMenuItemSeparator(),
            Item(() => _localizer["About_Privacy"], new ActionCommand(() => Run(() => _openUri(AboutViewModel.PrivacyUri))), null),
            Item(() => _localizer["About_License"], new ActionCommand(() => Run(() => _openUri(AboutViewModel.LicenseUri))), null),
            new NativeMenuItemSeparator(),
            Item(() => _localizer["About_OpenLogs"], new ActionCommand(() => Run(() => OpenFolderAsync(_paths.LogDirectory))), null),
            Item(() => _localizer["About_OpenData"], new ActionCommand(() => Run(() => OpenFolderAsync(_paths.DataDirectory))), null)));
        return menu;
    }

    /// <summary>
    /// Creates an item that does something.
    /// </summary>
    /// <param name="text">Reads the localized text.</param>
    /// <param name="command">What the item does.</param>
    /// <param name="gesture">The shortcut; optional.</param>
    /// <returns>The item.</returns>
    private NativeMenuItem Item(Func<string> text, System.Windows.Input.ICommand command, KeyGesture? gesture)
    {
        var item = new NativeMenuItem(text()) { Command = command, Gesture = gesture };
        _items.Add((item, text));
        return item;
    }

    /// <summary>
    /// Creates a top-level menu.
    /// </summary>
    /// <param name="text">Reads the localized title.</param>
    /// <param name="children">The entries.</param>
    /// <returns>The item holding the submenu.</returns>
    private NativeMenuItem Submenu(Func<string> text, params NativeMenuItemBase[] children)
    {
        var sub = new NativeMenu();
        foreach (var child in children)
        {
            sub.Items.Add(child);
        }

        var item = new NativeMenuItem(text()) { Menu = sub };
        _items.Add((item, text));
        return item;
    }

    /// <summary>
    /// Creates an entry that needs the search box and is disabled while a page without one is shown.
    /// </summary>
    /// <param name="action">What it does.</param>
    /// <returns>The command.</returns>
    private ActionCommand SearchCommand(Action action)
    {
        var command = new ActionCommand(action, () => !_main.IsInfoPageShown);
        _searchCommands.Add(command);
        return command;
    }

    /// <summary>
    /// Starts a task of a menu entry without waiting for it; nothing else observes it.
    /// </summary>
    /// <param name="start">Starts the work.</param>
    private async void Run(Func<Task> start)
    {
        try
        {
            await start();
        }
        catch (Exception ex)
        {
            // A menu entry has nowhere to show an error; the failure is only recorded.
            _logger?.LogWarning(ex, "A menu entry failed");
        }
    }

    /// <summary>
    /// Opens a folder in the file manager and records when the system refused.
    /// </summary>
    /// <param name="path">The folder.</param>
    /// <returns>A task that completes when the request has been made.</returns>
    private async Task OpenFolderAsync(string path)
    {
        if (!await _dialogs.OpenFolderAsync(path))
        {
            _logger?.LogWarning("The system did not open a folder from the menu");
        }
    }

    /// <summary>
    /// Updates the entries that need the search box after another page was shown.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnMainPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.IsInfoPageShown))
        {
            _searchCommands.ForEach(c => c.RaiseCanExecuteChanged());
        }
    }

    /// <summary>
    /// Shows or hides the search conditions.
    /// </summary>
    private void ToggleFilter()
    {
        _main.Filter.IsExpanded = !_main.Filter.IsExpanded;
    }

    /// <summary>
    /// Re-reads every text after the language changed.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        foreach (var (item, text) in _items)
        {
            item.Header = text();
        }
    }

    /// <summary>
    /// A command that runs a plain action and may be disabled.
    /// </summary>
    /// <param name="action">What to run.</param>
    /// <param name="canExecute">Tells whether the action is possible now; <see langword="null"/> means always.</param>
    private sealed class ActionCommand(Action action, Func<bool>? canExecute = null) : System.Windows.Input.ICommand
    {
        /// <inheritdoc />
        public event EventHandler? CanExecuteChanged;

        /// <inheritdoc />
        public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;

        /// <inheritdoc />
        public void Execute(object? parameter) => action();

        /// <summary>
        /// Tells the menu to ask again whether the action is possible.
        /// </summary>
        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
