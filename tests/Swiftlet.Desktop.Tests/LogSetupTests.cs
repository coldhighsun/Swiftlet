using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Extensions.Logging;
using Swiftlet.Application.Logging;
using Swiftlet.Desktop.Hosting;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests for <see cref="LogSetup"/>.
/// </summary>
public sealed class LogSetupTests : IDisposable
{
    /// <summary>
    /// The temporary log directory of the test.
    /// </summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "swiftlet-log-" + Guid.NewGuid().ToString("N"));

    /// <summary>
    /// Verifies the defaults are 10 MB per file and 7 files kept.
    /// </summary>
    [Fact]
    public void Defaults_AreTenMegabytesAndSevenFiles()
    {
        LogSetup.FileSizeLimitBytes.Should().Be(10 * 1024 * 1024);
        LogSetup.RetainedFiles.Should().Be(7);
    }

    /// <summary>
    /// Verifies a file that passes the size limit rolls over to a new file.
    /// </summary>
    [Fact]
    public void Create_SizeLimitExceeded_StartsNewFile()
    {
        using (var logger = LogSetup.Create(_directory, fileSizeLimitBytes: 2000, retainedFiles: 50))
        {
            for (var i = 0; i < 40; i++)
            {
                logger.Information("line {Index} {Padding}", i, new string('x', 100));
            }
        }

        Directory.GetFiles(_directory, "swiftlet-*.log").Length.Should().BeGreaterThan(1);
    }

    /// <summary>
    /// Verifies only the configured number of files is kept.
    /// </summary>
    [Fact]
    public void Create_MoreFilesThanLimit_KeepsOnlyNewest()
    {
        using (var logger = LogSetup.Create(_directory, fileSizeLimitBytes: 500, retainedFiles: 3))
        {
            for (var i = 0; i < 60; i++)
            {
                logger.Information("line {Index} {Padding}", i, new string('x', 100));
            }
        }

        Directory.GetFiles(_directory, "swiftlet-*.log").Length.Should().Be(3);
    }

    /// <summary>
    /// Verifies the default level writes information but neither debug messages nor framework information.
    /// </summary>
    [Fact]
    public void Create_DefaultLevel_WritesInformationButNotDebugOrFrameworkInformation()
    {
        using (var logger = LogSetup.Create(_directory))
        {
            logger.ForContext("SourceContext", "Swiftlet.Application.Thing").Debug("swiftlet-debug-marker");
            logger.ForContext("SourceContext", "Swiftlet.Application.Thing").Information("swiftlet-info-marker");
            logger.ForContext("SourceContext", "Microsoft.EntityFrameworkCore.Query").Information("framework-info-marker");
        }

        var text = ReadLogs();
        text.Should().Contain("swiftlet-info-marker").And.NotContain("swiftlet-debug-marker")
            .And.NotContain("framework-info-marker");
    }

    /// <summary>
    /// Verifies switching to debug while the logger runs writes debug messages at once, still without framework
    /// information.
    /// </summary>
    [Fact]
    public void Apply_Debug_WritesDebugAtOnceButNotFrameworkInformation()
    {
        var levels = new LogLevelController();
        using (var logger = LogSetup.Create(_directory, levels: levels))
        {
            var source = logger.ForContext("SourceContext", "Swiftlet.Application.Thing");
            source.Debug("before-marker");
            levels.Apply("debug");
            source.Debug("after-marker");
            logger.ForContext("SourceContext", "Microsoft.EntityFrameworkCore.Query").Information("framework-info-marker");
        }

        ReadLogs().Should().Contain("after-marker").And.NotContain("before-marker").And.NotContain("framework-info-marker");
    }

    /// <summary>
    /// Verifies switching to errors only silences warnings of the application and of the framework.
    /// </summary>
    [Fact]
    public void Apply_Error_SilencesWarningsEverywhere()
    {
        var levels = new LogLevelController();
        using (var logger = LogSetup.Create(_directory, levels: levels))
        {
            levels.Apply("error");
            logger.ForContext("SourceContext", "Swiftlet.Application.Thing").Warning("swiftlet-warning-marker");
            logger.ForContext("SourceContext", "Microsoft.EntityFrameworkCore.Query").Warning("framework-warning-marker");
            logger.ForContext("SourceContext", "Microsoft.EntityFrameworkCore.Query").Error("framework-error-marker");
        }

        ReadLogs().Should().Contain("framework-error-marker").And.NotContain("swiftlet-warning-marker")
            .And.NotContain("framework-warning-marker");
    }

    /// <summary>
    /// Verifies an unknown stored level counts as information.
    /// </summary>
    [Fact]
    public void Apply_UnknownValue_UsesInformation()
    {
        var levels = new LogLevelController();

        levels.Apply("debug");
        levels.Apply("nonsense");

        levels.Application.MinimumLevel.Should().Be(Serilog.Events.LogEventLevel.Information);
    }

    /// <summary>
    /// Reads everything the logger wrote.
    /// </summary>
    /// <returns>The text of all log files.</returns>
    private string ReadLogs()
    {
        return string.Concat(Directory.GetFiles(_directory).Select(File.ReadAllText));
    }

    /// <summary>
    /// Verifies the tags of a mail scope are printed in front of the message, the innermost scope wins, and a line outside
    /// any scope has none.
    /// </summary>
    [Fact]
    public void Create_MailScopes_PrintsTagsBeforeTheMessage()
    {
        using (var serilog = LogSetup.Create(_directory))
        using (var factory = new SerilogLoggerFactory(serilog))
        {
            var logger = factory.CreateLogger("Swiftlet.Test");
            using (logger.BeginMailScope("me@example.com", "INBOX"))
            {
                logger.LogInformation("in folder");
                using (logger.BeginMailScope("you@example.com"))
                {
                    logger.LogInformation("in account");
                }
            }

            logger.LogInformation("outside");
        }

        var text = string.Concat(Directory.GetFiles(_directory).Select(File.ReadAllText));
        text.Should().Contain("[INF] [me@example.com] [INBOX] in folder")
            .And.Contain("[INF] [you@example.com] in account")
            .And.Contain("[INF] outside");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
