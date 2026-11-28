using Avalonia.Controls;

namespace Swiftlet.Desktop.Hosting;

/// <summary>
/// Makes the close button of a window hide it, so the application keeps running behind its tray icon.
/// </summary>
public static class CloseToTray
{
    /// <summary>
    /// Decides whether a closing window is hidden instead. Only closing the window itself counts: quitting the
    /// application and ending the system session go through. Whether code asked for it says nothing, because the close
    /// button of a merged title bar calls <see cref="Window.Close()"/>, so code that has to end the window quits the
    /// application instead.
    /// </summary>
    /// <param name="enabled">Whether the user wants the application to stay in the tray.</param>
    /// <param name="reason">Why the window is closing.</param>
    /// <returns><see langword="true"/> if the window is hidden and stays open.</returns>
    public static bool ShouldHide(bool enabled, WindowCloseReason reason)
    {
        return enabled && reason == WindowCloseReason.WindowClosing;
    }

    /// <summary>
    /// Applies the rule to a window.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <param name="enabled">Reads the current setting each time the window is closing.</param>
    public static void Attach(Window window, Func<bool> enabled)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(enabled);
        window.Closing += (_, e) =>
        {
            if (ShouldHide(enabled(), e.CloseReason))
            {
                e.Cancel = true;
                window.Hide();
            }
        };
    }
}
