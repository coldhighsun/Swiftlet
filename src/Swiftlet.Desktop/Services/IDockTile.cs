namespace Swiftlet.Desktop.Services;

/// <summary>
/// The application's tile in the macOS Dock.
/// </summary>
public interface IDockTile
{
    /// <summary>
    /// Shows a text in the badge on the icon.
    /// </summary>
    /// <param name="label">The text, or null to remove the badge.</param>
    void SetBadge(string? label);

    /// <summary>
    /// Makes the icon bounce once; the system ignores it while the application is in front.
    /// </summary>
    void RequestAttention();
}
