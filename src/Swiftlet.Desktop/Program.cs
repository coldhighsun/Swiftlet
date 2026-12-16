using Avalonia;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Swiftlet.Application;
using Swiftlet.Application.Abstractions;
using Swiftlet.Application.Ai;
using Swiftlet.Desktop.Hosting;
using Swiftlet.Desktop.Html;
using Swiftlet.Desktop.Localization;
using Swiftlet.Desktop.Services;
using Swiftlet.Desktop.Settings;
using Swiftlet.Desktop.ViewModels;
using Swiftlet.Desktop.ViewModels.Ai;
using Swiftlet.Desktop.ViewModels.Contacts;
using Swiftlet.Desktop.ViewModels.Main;
using Swiftlet.Desktop.ViewModels.Settings;
using Swiftlet.Infrastructure;
using Swiftlet.Infrastructure.Mail;
using Swiftlet.Infrastructure.Persistence;
using Swiftlet.Infrastructure.Persistence.Encryption;
using Swiftlet.Infrastructure.Security;

namespace Swiftlet.Desktop;

/// <summary>
/// Application entry point.
/// </summary>
internal static class Program
{
    /// <summary>
    /// How long a second instance waits for the first one to answer or to finish quitting.
    /// </summary>
    private static readonly TimeSpan InstanceTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long <c>--quit</c> keeps trying to reach the running instance.
    /// </summary>
    private static readonly TimeSpan QuitTimeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// The command-line argument that asks the running instance to quit.
    /// </summary>
    private const string QuitArgument = "--quit";

    /// <summary>
    /// Starts the host (database, background sync) and then the desktop application.
    /// </summary>
    /// <param name="args">The command-line arguments.</param>
    [STAThread]
    public static void Main(string[] args)
    {
        MailEncodings.Register();
        // SWIFTLET_DATA_DIR lets screenshots and experiments run on a separate data directory; unset, the usual one is used.
        var dataOverride = Environment.GetEnvironmentVariable("SWIFTLET_DATA_DIR");
        var dataDirectory = string.IsNullOrWhiteSpace(dataOverride)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Swiftlet")
            : Path.GetFullPath(dataOverride);

        // Only one instance may use the data, so this comes before anything else touches it.
        // "--quit" (used by the installer) only asks a running instance to quit and never starts the application.
        var quit = args.Contains(QuitArgument, StringComparer.OrdinalIgnoreCase);
        var (outcome, instance) = SingleInstance.AcquireAsync(
            dataDirectory,
            quit ? QuitTimeout : InstanceTimeout,
            quit ? SingleInstanceRequest.Quit : SingleInstanceRequest.Activate).GetAwaiter().GetResult();
        using var singleInstance = instance;
        if (singleInstance is null || quit)
        {
            ReportSecondInstance(dataDirectory, outcome);
            return;
        }

        InstallerMutex.Hold();

        // The default content root is the working directory, which is "/" for a macOS application bundle started from
        // Finder; configuration files are watched there, so the application's own directory is used instead.
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory,
        });
        var paths = new AppPaths(dataDirectory);
        var logLevels = new LogLevelController();
        var logger = LogSetup.Create(paths.LogDirectory, levels: logLevels);
        builder.Services.AddSerilog(logger, dispose: true);
        LogProcessWideFailures(logger);
        logger.Information(
            "Swiftlet starting: version {Version}, {OS}, data directory {DataDirectory}",
            AppVersion.Full,
            System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            dataDirectory);
        ProtectDataDirectory(dataDirectory, logger);
        singleInstance.Logger = new Serilog.Extensions.Logging.SerilogLoggerFactory(logger).CreateLogger(typeof(SingleInstance).FullName!);
        builder.Services.AddSingleton(singleInstance);
        builder.Services.AddSingleton(paths);
        builder.Services.AddApplication();
        builder.Services.AddInfrastructure(dataDirectory);
        var settings = builder.Services.AddAppSettings(Path.Combine(dataDirectory, "settings.json"));

        // The logger exists before the settings are read, so the saved level is applied now and follows later changes.
        logLevels.Apply(settings.LogLevel);
        settings.LogLevelChanged += (_, _) => logLevels.Apply(settings.LogLevel);
        LocalizationManager.Instance.SetPreference(settings.Load());
        builder.Services.AddSingleton<ILocalizer>(LocalizationManager.Instance);
        builder.Services.AddSingleton<IUiLanguage, LocalizerUiLanguage>();
        builder.Services.AddSingleton<LanguageSelectorViewModel>();
        builder.Services.AddSingleton<IRequestDispatcher, ScopedRequestDispatcher>();
        builder.Services.AddSingleton<IDialogService, AvaloniaDialogService>();
        builder.Services.AddSingleton<IContactDirectory, ContactDirectory>();
        builder.Services.AddSingleton<IUiThread, AvaloniaUiThread>();
        builder.Services.AddSingleton<IThemeApplier, AvaloniaThemeApplier>();
        builder.Services.AddSingleton<IColorModeSource, AvaloniaColorModeSource>();
        builder.Services.AddSingleton(_ => PlatformAutoStart.Create(Environment.ProcessPath));
        builder.Services.AddSingleton(sp => new HtmlPreviewStore(Path.GetTempPath(), sp.GetService<ILogger<HtmlPreviewStore>>()));
        builder.Services.AddSingleton<MainWindowViewModel>();
        builder.Services.AddSingleton<AiActivityTracker>();
        builder.Services.AddSingleton<AiJobRegistry>();
        builder.Services.AddSingleton<AiAssistViewModel>();
        builder.Services.AddTransient<AddAccountViewModel>();
        builder.Services.AddTransient<EditAccountViewModel>();
        builder.Services.AddTransient<LabelManagerViewModel>();
        builder.Services.AddTransient<ContactsViewModel>();
        builder.Services.AddTransient<SettingsViewModel>();
        builder.Services.AddTransient<AboutViewModel>();
        builder.Services.AddSingleton<IUpdateService>(sp => GitHubUpdateService.Create(
            AppVersion.Display,
            dataDirectory,
            sp.GetRequiredService<IAppSettings>(),
            () => sp.GetRequiredService<IDialogService>().HasUnsavedWorkWindows,
            sp.GetRequiredService<ILocalizer>(),
            sp.GetService<ILogger<GitHubUpdateService>>()));
        builder.Services.AddTransient<AiSettingsViewModel>();
        builder.Services.ConfigureHostShutdown();

        using var host = builder.Build();
        // Mail previews are plain text: those a crashed run left behind are removed now, this run's own ones on exit.
        var previews = host.Services.GetRequiredService<HtmlPreviewStore>();
        previews.RemoveLeftovers();
        var startup = new AppStartup(host, InitializeDatabaseAsync, host.Services.GetService<ILogger<AppStartup>>());

        try
        {
            BuildAvaloniaApp(host.Services, startup).StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            // From here on a newly started instance waits for this one to be gone instead of asking it for its window.
            singleInstance.StopListening();
            previews.Clear();
            if (startup.IsStarted)
            {
                HostShutdown.Stop(host, logger);
            }

            logger.Information("Swiftlet stopped");
        }
    }

    /// <summary>
    /// Logs why this process ends without starting. The log of the running instance is left alone when all went well.
    /// </summary>
    /// <param name="dataDirectory">The application data directory.</param>
    /// <param name="outcome">How the attempt to start ended.</param>
    private static void ReportSecondInstance(string dataDirectory, SingleInstanceOutcome outcome)
    {
        if (outcome != SingleInstanceOutcome.Unavailable)
        {
            return;
        }

        using var logger = LogSetup.Create(Path.Combine(dataDirectory, "logs"));
        logger.Warning("Swiftlet did not start: another instance holds the data directory but did not answer");
    }

    /// <summary>
    /// Keeps other local users out of the mail data.
    /// </summary>
    /// <param name="dataDirectory">The application data directory.</param>
    /// <param name="logger">The logger.</param>
    private static void ProtectDataDirectory(string dataDirectory, Serilog.ILogger logger)
    {
        try
        {
            DataDirectoryProtection.RestrictToCurrentUser(dataDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Some file systems refuse permission changes; the application still works, so it starts anyway.
            logger.Warning(ex, "Could not restrict access to the data directory {DataDirectory}", dataDirectory);
        }
    }

    /// <summary>
    /// Records failures nobody handled (any thread, unobserved tasks, the UI thread) so they are not lost; they are not swallowed.
    /// </summary>
    /// <param name="logger">The logger.</param>
    private static void LogProcessWideFailures(Serilog.ILogger logger)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            logger.Fatal(e.ExceptionObject as Exception, "Unhandled exception (terminating: {Terminating})", e.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, e) =>
            logger.Error(e.Exception, "Unobserved task exception");
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
            logger.Error(e.Exception, "Unhandled exception on the UI thread");
    }

    /// <summary>
    /// Builds the Avalonia application configuration.
    /// </summary>
    /// <param name="services">The application's service provider.</param>
    /// <param name="startup">Starts the application once the databases are ready.</param>
    /// <returns>The configured app builder.</returns>
    public static AppBuilder BuildAvaloniaApp(IServiceProvider services, AppStartup startup)
    {
        var hardwareRendering = services.GetService<IAppSettings>()?.UseHardwareRendering ?? true;
        services.GetService<ILoggerFactory>()?.CreateLogger("Swiftlet.Desktop.Startup")
            .LogInformation("Hardware rendering: {HardwareRendering}", hardwareRendering);
        var builder = AppBuilder.Configure(() => new App(services, startup))
            .UsePlatformDetect()
            .UseHardwareRendering(hardwareRendering);

        // macOS draws with the system font (see Controls.axaml), so the bundled Inter is not loaded there.
        if (!OperatingSystem.IsMacOS())
        {
            builder = builder.WithInterFont();
        }

        return builder.LogToTrace();
    }

    /// <summary>
    /// Creates the database schema before anything reads from it.
    /// </summary>
    /// <param name="services">The service provider.</param>
    /// <param name="progress">Told which database is being opened; optional.</param>
    /// <returns>A task that completes when the schema is ready.</returns>
    private static async Task InitializeDatabaseAsync(IServiceProvider services, IProgress<StartupProgress>? progress)
    {
        progress?.Report(new StartupProgress(StartupStage.OpeningDatabase));
        await using var scope = services.CreateAsyncScope();
        if (services.GetRequiredService<IDatabaseProtection>().Status == DatabaseProtectionStatus.NotEncryptedNoKeychain)
        {
            services.GetRequiredService<ILoggerFactory>().CreateLogger("Swiftlet.Desktop.Startup")
                .LogWarning("The local mail data is not encrypted because no system keychain is available");
        }

        var global = scope.ServiceProvider.GetRequiredService<GlobalDbContext>();
        await SqliteSchemaInitializer.InitializeGlobalAsync(global);

        await services.GetRequiredService<IRemoteImageRules>().LoadAsync();

        // Existing account databases are opened once so their schema upgrades run before the UI reads them.
        var factory = scope.ServiceProvider.GetRequiredService<IAccountDbContextFactory>();
        var accountIds = await global.Accounts.AsNoTracking().Select(a => a.Id).ToListAsync();
        for (var index = 0; index < accountIds.Count; index++)
        {
            progress?.Report(new StartupProgress(StartupStage.OpeningAccount, index + 1, accountIds.Count));
            await using var accountContext = await factory.CreateAsync(accountIds[index]);
        }
    }
}
