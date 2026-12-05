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
    /// Finds the window that has the focus.
    /// </summary>
    /// <param name="application">The running application.</param>
    /// <returns>The window, or <see langword="null"/> when none is active.</returns>
    private static Window? ActiveWindow(Avalonia.Application application)
    {
        return (application.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.FirstOrDefault(w => w.IsActive);
    }
}
