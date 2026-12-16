using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Swiftlet.Desktop.Controls;

namespace Swiftlet.Desktop.Hosting;

/// <summary>
/// What the menu entries Close Window and Minimize do to the window that has the focus.
/// </summary>
internal static class MacWindowActions
{
    /// <summary>
    /// Closes the window that has the focus, the way its own close button does.
    /// </summary>
    /// <param name="application">The running application.</param>
    public static void CloseActive(Avalonia.Application application)
    {
        if (ActiveWindow(application) is not { } window)
        {
            return;
        }

        // A dialog with unsaved changes asks about them only when the user closes it, and Close() does not count as that;
        // its close button runs its CloseCommand, so the menu entry does the same.
        if (window.Content is DialogFrame { CloseCommand: { } close } && close.CanExecute(null))
        {
            close.Execute(null);
            return;
        }

        window.Close();
    }

    /// <summary>
    /// Minimizes the window that has the focus.
    /// </summary>
    /// <param name="application">The running application.</param>
    public static void MinimizeActive(Avalonia.Application application)
    {
        if (ActiveWindow(application) is { } window)
        {
            window.WindowState = WindowState.Minimized;
        }
    }

    /// <summary>
    /// Toggles the window that has the focus between the size the user set and the largest size, like the Zoom entry of
    /// the Window menu. A dialog cannot be maximized and stays as it is.
    /// </summary>
    /// <param name="application">The running application.</param>
    public static void ZoomActive(Avalonia.Application application)
    {
        if (ActiveWindow(application) is { CanMaximize: true } window)
        {
            window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
    }

    /// <summary>
    /// Switches a window into or out of full screen mode.
    /// </summary>
    /// <param name="window">The window; the menu names the main window, so it always acts on that one.</param>
    public static void ToggleFullScreen(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (window.CanResize)
        {
            window.WindowState = window.WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;
        }
    }

    /// <summary>
    /// Brings every open window of the application in front of the windows of other applications. Dialogs come last, so
    /// the window they belong to never ends up above them.
    /// </summary>
    /// <param name="application">The running application.</param>
    public static void BringAllToFront(Avalonia.Application application)
    {
        if (application.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime lifetime)
        {
            return;
        }

        foreach (var window in lifetime.Windows.Where(w => w.IsVisible && w.WindowState != WindowState.Minimized).OrderBy(w => w.Owner is null ? 0 : 1))
        {
            window.Activate();
        }
    }

    /// <summary>
    /// Tells whether an edit entry has something to act on: the focused text box, or, for entries that only read, also
    /// selectable text. Other controls, such as the web view, take their own keys and have no entry point here.
    /// </summary>
    /// <param name="application">The running application.</param>
    /// <param name="readOnlyToo">Whether selectable text counts as well.</param>
    /// <returns><see langword="true"/> when the entry can act.</returns>
    public static bool CanEdit(Avalonia.Application application, bool readOnlyToo)
    {
        var focused = ActiveWindow(application)?.FocusManager?.GetFocusedElement();
        return focused is TextBox || (readOnlyToo && focused is SelectableTextBlock);
    }

    /// <summary>
    /// Runs an edit command on the focused text box, or the one that reads on the focused selectable text.
    /// </summary>
    /// <param name="application">The running application.</param>
    /// <param name="onTextBox">What to do with a text box.</param>
    /// <param name="onText">What to do with selectable text; <see langword="null"/> when the entry does not apply to it.</param>
    public static void EditFocused(Avalonia.Application application, Action<TextBox> onTextBox, Action<SelectableTextBlock>? onText = null)
    {
        ArgumentNullException.ThrowIfNull(onTextBox);
        switch (ActiveWindow(application)?.FocusManager?.GetFocusedElement())
        {
            case TextBox box:
                onTextBox(box);
                break;
            case SelectableTextBlock text when onText is not null:
                onText(text);
                break;
        }
    }

    /// <summary>
    /// Finds the window that has the focus.
    /// </summary>
    /// <param name="application">The running application.</param>
    /// <returns>The window, or <see langword="null"/> when none is active.</returns>
    private static Window? ActiveWindow(Avalonia.Application application)
    {
        return (application.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.FirstOrDefault(w => w.IsActive);
    }
}
