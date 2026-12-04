using Serilog.Events;

namespace Swiftlet.Desktop.Settings;

/// <summary>
/// The log detail the user can choose.
/// </summary>
public static class LogLevelSetting
{
    /// <summary>
    /// Everything, including debugging detail.
    /// </summary>
    public const string Debug = "debug";

    /// <summary>
    /// Normal operation messages, warnings and errors (the default).
    /// </summary>
    public const string Information = "information";

    /// <summary>
    /// Warnings and errors only.
    /// </summary>
    public const string Warning = "warning";

    /// <summary>
    /// Errors only.
    /// </summary>
    public const string Error = "error";

    /// <summary>
    /// Maps a stored value to a known level.
    /// </summary>
    /// <param name="value">The stored value.</param>
    /// <returns>The value when it is known, otherwise <see cref="Information"/>.</returns>
    public static string Normalize(string? value)
    {
        return value is Debug or Warning or Error ? value : Information;
    }

    /// <summary>
    /// Converts a stored value to the logging framework's level.
    /// </summary>
    /// <param name="value">The stored value; unknown values count as <see cref="Information"/>.</param>
    /// <returns>The matching level.</returns>
    public static LogEventLevel ToLogEventLevel(string? value)
    {
        return Normalize(value) switch
        {
            Debug => LogEventLevel.Debug,
            Warning => LogEventLevel.Warning,
            Error => LogEventLevel.Error,
            _ => LogEventLevel.Information,
        };
    }
}
