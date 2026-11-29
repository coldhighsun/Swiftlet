using Avalonia.Styling;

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
    /// Initializes a new instance of the <see cref="AvaloniaColorModeSource"/> class.
    /// </summary>
    public AvaloniaColorModeSource()
    {
        if (_application is not null)
        {
            _application.ActualThemeVariantChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public bool IsDark => _application?.ActualThemeVariant == ThemeVariant.Dark;
}
