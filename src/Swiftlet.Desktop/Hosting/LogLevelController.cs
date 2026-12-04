using Serilog.Core;
using Serilog.Events;
using Swiftlet.Desktop.Settings;

namespace Swiftlet.Desktop.Hosting;

/// <summary>
/// Holds the minimum levels of the application logger so that they can change while it runs.
/// </summary>
internal sealed class LogLevelController
{
    /// <summary>
    /// The least detailed level the framework namespaces (<c>Microsoft.*</c>) are ever logged at.
    /// </summary>
    private const LogEventLevel FrameworkFloor = LogEventLevel.Warning;

    /// <summary>
    /// Creates the controller with the default level.
    /// </summary>
    public LogLevelController()
    {
        Apply(LogLevelSetting.Information);
    }

    /// <summary>
    /// Gets the switch that controls the minimum level of the application's own messages and of everything else.
    /// </summary>
    public LoggingLevelSwitch Application { get; } = new();

    /// <summary>
    /// Gets the switch for the framework namespaces: the chosen level, but never more detailed than a warning.
    /// </summary>
    public LoggingLevelSwitch Framework { get; } = new();

    /// <summary>
    /// Applies a stored level at once.
    /// </summary>
    /// <param name="value">The stored level; unknown values count as information.</param>
    public void Apply(string? value)
    {
        var level = LogLevelSetting.ToLogEventLevel(value);
        Application.MinimumLevel = level;
        Framework.MinimumLevel = level > FrameworkFloor ? level : FrameworkFloor;
    }
}
