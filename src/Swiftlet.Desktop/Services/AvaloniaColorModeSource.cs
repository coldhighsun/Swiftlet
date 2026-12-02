using Avalonia.Styling;
using Swiftlet.Desktop.Settings;

namespace Swiftlet.Desktop.Services;

/// <summary>
/// The Avalonia implementation of <see cref="IColorModeSource"/>. It must be created after the application, and lives
/// as long as it.
/// </summary>
public sealed class AvaloniaColorModeSource : IColorModeSource
{
    /// <summary>
    /// The running application, or <see langword="null"/> when there is none.
    /// </summary>
    private readonly Avalonia.Application? _application = Avalonia.Application.Current;

    /// <summary>
    /// The settings that say whether mail follows the theme; <see langword="null"/> means it does.
    /// </summary>
    private readonly IAppSettings? _settings;

    /// <summary>
    /// Initializes a new instance of the <see cref="AvaloniaColorModeSource"/> class.
    /// </summary>
    /// <param name="settings">The settings that say whether mail follows the theme; optional, mail follows it without one.</param>
    public AvaloniaColorModeSource(IAppSettings? settings = null)
    {
        _settings = settings;
        if (_application is not null)
        {
            _application.ActualThemeVariantChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        }

        if (settings is not null)
        {
            settings.MailFollowsThemeChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public bool IsHtmlMailDark => _application?.ActualThemeVariant == ThemeVariant.Dark && (_settings?.MailFollowsTheme ?? true);
}
