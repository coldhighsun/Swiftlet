namespace Swiftlet.Desktop.Services;

/// <summary>
/// Tells whether HTML mail is drawn dark: the application theme is dark (following the system while the theme
/// preference says so) and the user lets mail follow the theme.
/// </summary>
public interface IColorModeSource
{
    /// <summary>
    /// Raised on the UI thread after <see cref="IsHtmlMailDark"/> may have changed (theme or setting).
    /// </summary>
    event EventHandler? Changed;

    /// <summary>
    /// Gets a value indicating whether HTML mail is drawn dark, which needs both a dark theme and mail following it.
    /// </summary>
    bool IsHtmlMailDark { get; }
}
