using Avalonia.Controls;
using Avalonia.Input;
using CommunityToolkit.Mvvm.Input;
using Swiftlet.Desktop.Localization;

namespace Swiftlet.Desktop.Hosting;

/// <summary>
/// The application menu on macOS (the one named after the program). It must be installed before the framework first shows
/// the menu bar, because a menu set later is not exported again, so it holds what every window needs: the settings, and
/// closing and minimizing the window that has the focus (the other windows have no menu of their own). The entries stay
/// disabled until <see cref="IsReady"/> is set, because the splash screen and the startup window must not be closed or
/// covered by a dialog. It follows the language for as long as the program runs.
/// </summary>
public sealed class MacApplicationMenu
{
    /// <summary>
    /// The localizer.
    /// </summary>
    private readonly ILocalizer _localizer;

    /// <summary>
    /// The entries with the way to read their text.
    /// </summary>
    private readonly List<(NativeMenuItem Item, Func<string> Text)> _items = [];

    /// <summary>
    /// The commands of the entries, which are asked again when <see cref="IsReady"/> changes.
    /// </summary>
    private readonly List<RelayCommand> _commands = [];

    /// <summary>
    /// Whether the entries may be used.
    /// </summary>
    private bool _isReady;

    /// <summary>
    /// Initializes a new instance of the <see cref="MacApplicationMenu"/> class and installs the menu.
    /// </summary>
    /// <param name="application">The application the menu belongs to.</param>
    /// <param name="localizer">The localizer.</param>
    /// <param name="openSettings">Opens the settings window.</param>
    /// <param name="openAbout">Opens the about page.</param>
    public MacApplicationMenu(Avalonia.Application application, ILocalizer localizer, Action openSettings, Action openAbout)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(openSettings);
        ArgumentNullException.ThrowIfNull(openAbout);
        _localizer = localizer;

        // The system appends its own entries (Services, Hide, Quit) after these; the default "About Avalonia" is replaced.
        Menu = new NativeMenu();
        Menu.Items.Add(Item(() => _localizer["Menu_About"], openAbout, null));
        Menu.Items.Add(new NativeMenuItemSeparator());
        Menu.Items.Add(Item(() => _localizer["Menu_Settings"], openSettings, new KeyGesture(Key.OemComma, KeyModifiers.Meta)));
        Menu.Items.Add(new NativeMenuItemSeparator());
        Menu.Items.Add(Item(() => _localizer["Menu_CloseWindow"], () => MacWindowActions.CloseActive(application), new KeyGesture(Key.W, KeyModifiers.Meta)));
        Menu.Items.Add(Item(() => _localizer["Menu_Minimize"], () => MacWindowActions.MinimizeActive(application), new KeyGesture(Key.M, KeyModifiers.Meta)));
        NativeMenu.SetMenu(application, Menu);
        localizer.LanguageChanged += OnLanguageChanged;
    }

    /// <summary>
    /// Gets the menu that was installed.
    /// </summary>
    internal NativeMenu Menu { get; }

    /// <summary>
    /// Gets or sets a value indicating whether the entries may be used: the main window has taken over from the splash
    /// screen and the startup window.
    /// </summary>
    public bool IsReady
    {
        get => _isReady;
        set
        {
            _isReady = value;
            _commands.ForEach(c => c.NotifyCanExecuteChanged());
        }
    }

    /// <summary>
    /// Creates an entry that is enabled while the menu is ready.
    /// </summary>
    /// <param name="text">Reads the localized text.</param>
    /// <param name="action">What it does.</param>
    /// <param name="gesture">The shortcut; optional.</param>
    /// <returns>The entry.</returns>
    private NativeMenuItem Item(Func<string> text, Action action, KeyGesture? gesture)
    {
        // The command itself does not look at its own CanExecute when something calls Execute, so the action checks too.
        var command = new RelayCommand(
            () =>
            {
                if (_isReady)
                {
                    action();
                }
            },
            () => _isReady);
        _commands.Add(command);
        var item = new NativeMenuItem(text()) { Command = command, Gesture = gesture };
        _items.Add((item, text));
        return item;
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
}
