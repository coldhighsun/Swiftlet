namespace Swiftlet.Desktop.Services;

/// <summary>
/// Tells whether the application is drawn dark, following the system while the theme preference says so.
/// </summary>
public interface IColorModeSource
{
    /// <summary>
    /// Raised on the UI thread after <see cref="IsDark"/> may have changed.
    /// </summary>
    event EventHandler? Changed;

    /// <summary>
    /// Gets a value indicating whether the dark theme is in effect.
    /// </summary>
    bool IsDark { get; }
}
