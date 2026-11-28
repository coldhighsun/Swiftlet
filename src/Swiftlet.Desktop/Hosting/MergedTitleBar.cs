using Avalonia.Controls;
using Avalonia.Controls.Chrome;

namespace Swiftlet.Desktop.Hosting;

/// <summary>
/// Lets the content of a window reach into its title bar, so the top row of the application takes its place.
/// </summary>
public static class MergedTitleBar
{
    /// <summary>
    /// The height of the title bar, which the top row of the window fills, in device-independent units.
    /// </summary>
    public const double Height = 48;

    /// <summary>
    /// Merges the title bar of a window with its content.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <param name="supported">Whether the platform supports it; otherwise the window keeps its system title bar.</param>
    public static void Apply(Window window, bool supported)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (!supported)
        {
            return;
        }

        window.ExtendClientAreaToDecorationsHint = true;
        window.ExtendClientAreaTitleBarHeightHint = Height;

        // Without the title, which the top row replaces, and without a full screen button.
        WindowDrawnDecorations.SetTitleBarDecorations(
            window,
            TitleBarDecorations.MinimizeButton | TitleBarDecorations.MaximizeButton | TitleBarDecorations.CloseButton);
    }
}
