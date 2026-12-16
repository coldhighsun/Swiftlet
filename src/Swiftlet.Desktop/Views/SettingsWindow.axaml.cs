using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Swiftlet.Desktop.Localization;

namespace Swiftlet.Desktop.Views;

/// <summary>
/// The dialog for changing application settings.
/// </summary>
public partial class SettingsWindow : Window
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SettingsWindow"/> class.
    /// </summary>
    public SettingsWindow()
    {
        InitializeComponent();
        if (UsesMacConventions(OperatingSystem.IsMacOS()))
        {
            // A settings window needs no place in the Dock, and it fits the pane, so it never has to grow.
            CanMinimize = false;
            CanMaximize = false;
            Pages.SelectionChanged += OnPageChanged;
            Opened += (_, _) => ShowPageTitle();

            // The names of the pages follow the language, so the title does as well; the pages re-read their names first.
            var localizer = LocalizationManager.Instance;
            EventHandler onLanguage = (_, _) => Dispatcher.UIThread.Post(ShowPageTitle, DispatcherPriority.Background);
            localizer.LanguageChanged += onLanguage;
            Closed += (_, _) => localizer.LanguageChanged -= onLanguage;
        }
    }

    /// <summary>
    /// The page that was shown when a settings window was last changed, so the next one opens on it.
    /// </summary>
    private static int _lastPage;

    /// <summary>
    /// Shows the page that was shown when a settings window was last changed. The application calls it for the windows it
    /// opens; a window made by other code starts on the first page.
    /// </summary>
    public void RestoreLastPage()
    {
        if (UsesMacConventions(OperatingSystem.IsMacOS()) && _lastPage >= 0 && _lastPage < Pages.ItemCount
            && Pages.Items.OfType<TabItem>().ElementAtOrDefault(_lastPage) is { IsVisible: true } page)
        {
            Pages.SelectedItem = page;
        }
    }

    /// <summary>
    /// Tells whether the window follows the macOS conventions for a settings window: the title names the pane, the
    /// window cannot be minimized and the last pane is shown again.
    /// </summary>
    /// <param name="isMacOS">Whether the application runs on macOS.</param>
    /// <returns><see langword="true"/> on macOS.</returns>
    internal static bool UsesMacConventions(bool isMacOS) => isMacOS;

    /// <summary>
    /// Remembers the page and puts its name into the window title.
    /// </summary>
    /// <param name="sender">The page list.</param>
    /// <param name="e">The event arguments.</param>
    private void OnPageChanged(object? sender, SelectionChangedEventArgs e)
    {
        // The window is created on the first page; a change before it is shown is the restore above or a request for another page.
        if (Pages.SelectedIndex >= 0)
        {
            _lastPage = Pages.SelectedIndex;
        }

        ShowPageTitle();
    }

    /// <summary>
    /// Names the selected page in the title of the window.
    /// </summary>
    private void ShowPageTitle()
    {
        if (Pages.SelectedItem is TabItem item && AutomationProperties.GetName(item) is { Length: > 0 } name)
        {
            Title = name;
        }
    }

    /// <summary>
    /// Selects the about page, which is the last one; nothing changes when the page is hidden.
    /// </summary>
    public void ShowAboutPage()
    {
        if (Pages.Items.OfType<TabItem>().LastOrDefault() is { IsVisible: true } about)
        {
            Pages.SelectedItem = about;
        }
    }
}
