using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Swiftlet.Application.Sync;
using Swiftlet.Desktop.Controls;
using Swiftlet.Desktop.Hosting;
using Swiftlet.Desktop.Localization;
using Swiftlet.Desktop.Services;
using Swiftlet.Desktop.Settings;
using Swiftlet.Desktop.ViewModels;
using Swiftlet.Desktop.ViewModels.Main;
using Swiftlet.Desktop.Views;
using Swiftlet.Infrastructure.Persistence;
using Swiftlet.Infrastructure.Persistence.Encryption;

namespace Swiftlet.Desktop;

/// <summary>
/// The Avalonia application.
/// </summary>
/// <param name="services">The application's service provider.</param>
/// <param name="startup">Starts the application once the databases are ready; omitted when there is nothing to prepare.</param>
public sealed class App(IServiceProvider services, AppStartup? startup) : Avalonia.Application
{
    /// <summary>
    /// Initializes a new instance of the <see cref="App"/> class with nothing to prepare. The XAML loader also looks for
    /// this constructor.
    /// </summary>
    /// <param name="services">The application's service provider.</param>
    public App(IServiceProvider services)
        : this(services, null)
    {
    }

    /// <summary>
    /// How long the splash screen is shown at least, so that a fast start does not only flash it.
    /// </summary>
    private static readonly TimeSpan MinimumSplashDuration = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Brings the current main window to the front.
    /// </summary>
    private WindowActivator? _activator;

    /// <summary>
    /// Loads the application XAML.
    /// </summary>
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        // The application menu has to exist before the framework exports it for the first time; a later one is ignored.
        if (OperatingSystem.IsMacOS() && services.GetService<ILocalizer>() is { } localizer)
        {
            Name = "Swiftlet";
            _macApplicationMenu = new MacApplicationMenu(
                this,
                localizer,
                () => _ = OpenSettingsFromMenuAsync(dialogs => dialogs.ShowSettingsAsync()),
                () => _ = OpenSettingsFromMenuAsync(dialogs => dialogs.ShowAboutAsync()));
        }
    }

    /// <summary>
    /// Applies the animation setting together with the system's reduce motion preference; set once the settings exist.
    /// </summary>
    private Action? _applyMotion;

    /// <summary>
    /// The application menu on macOS, which is enabled once the main window has taken over.
    /// </summary>
    private MacApplicationMenu? _macApplicationMenu;

    /// <summary>
    /// Opens the settings window or its about page for the application menu and records a failure, since nothing else
    /// observes the task.
    /// </summary>
    /// <param name="open">Shows the window.</param>
    /// <returns>A task that completes when the window has been opened; it never fails.</returns>
    private async Task OpenSettingsFromMenuAsync(Func<IDialogService, Task> open)
    {
        try
        {
            if (services.GetService<IDialogService>() is { } dialogs)
            {
                await open(dialogs);
            }
        }
        catch (Exception ex)
        {
            // The menu entry has nowhere to show an error; the failure is only recorded.
            services.GetService<ILogger<App>>()?.LogWarning(ex, "The settings window could not be opened from the menu");
        }
    }

    /// <summary>
    /// Creates the first window once the framework is initialized: the splash screen while the application starts, or
    /// the main window when it already has. A hidden start has no splash screen.
    /// </summary>
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            HoldShutdownForDraftSaves(desktop);

            // The saved theme is applied before the first window, so nothing flashes in the other one.
            if (services.GetService<IAppSettings>() is { } settings)
            {
                var theme = services.GetService<IThemeApplier>();
                theme?.Apply(settings.Theme);
                theme?.ApplyColorScheme(settings.ColorScheme);
                var logger = services.GetService<ILogger<App>>();
                void ApplyMotion() => Motion.Apply(this, SystemMotion.Effective(settings.EnableAnimations, SystemMotion.Reduces(logger)));
                ApplyMotion();

                // The settings window changes the choice on the UI thread, so it applies at once. The system's preference is read
                // again whenever a window of the application is activated, which is the earliest the user can have changed it.
                settings.EnableAnimationsChanged += (_, _) => ApplyMotion();
                _applyMotion = ApplyMotion;
            }

            if (startup is null || startup.IsStarted)
            {
                // The framework shows the main window on its own.
                ShowMain(desktop, CreateMainWindow());
                ShowWindowOnRequest();
            }
            else if (services.GetService<IAppSettings>() is { StartMinimized: true })
            {
                // No window exists while preparing, so only the application itself may end the process. A request to
                // show the window is kept until there is one.
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                Dispatcher.UIThread.Post(() => _ = LaunchAsync(desktop, startup, null));
            }
            else
            {
                var viewModel = new SplashViewModel(
                    services.GetRequiredService<ILocalizer>(),
                    services.GetRequiredService<IUiThread>());
                var splash = new SplashWindow { DataContext = viewModel };

                // Started once the splash screen is open, so that it is on screen during the work.
                splash.Opened += (_, _) => _ = LaunchAsync(desktop, startup, (splash, viewModel));
                Adopt(desktop, splash);
                ShowWindowOnRequest();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Starts the application and replaces the splash screen with the main window, or with the startup window when the
    /// databases need the user.
    /// </summary>
    /// <param name="desktop">The desktop lifetime.</param>
    /// <param name="pending">Starts the application once the databases are ready.</param>
    /// <param name="splash">The splash screen and its view model; <see langword="null"/> for a hidden start.</param>
    /// <returns>A task that completes when the next window has taken over.</returns>
    private async Task LaunchAsync(
        IClassicDesktopStyleApplicationLifetime desktop,
        AppStartup pending,
        (SplashWindow Window, SplashViewModel ViewModel)? splash)
    {
        try
        {
            var protection = services.GetRequiredService<IDatabaseProtection>();
            var started = await SplashStartup.RunAsync(
                () => pending.TryStartQuietlyAsync(protection, splash?.ViewModel),
                splash is null ? TimeSpan.Zero : MinimumSplashDuration,
                TimeProvider.System);

            // The new window takes over before the splash screen closes, so closing it does not end the application.
            if (started)
            {
                if (splash is { } shown)
                {
                    shown.ViewModel.Report(new StartupProgress(StartupStage.LoadingWindow));

                    // Creating the window blocks the UI thread, so the text is drawn first.
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                }

                var main = CreateMainWindow();
                if (!ShowMain(desktop, main))
                {
                    main.Show();
                }
            }
            else
            {
                desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
                var window = CreateStartupWindow(desktop, pending);
                Adopt(desktop, window);
                window.Show();
            }

            if (splash is { } finished)
            {
                // The next window has taken over, so the splash screen may take a moment to disappear.
                await Entrance.CloseWithFadeAsync(finished.Window, finished.Window.Card);
            }
            else
            {
                ShowWindowOnRequest();
            }
        }
        catch (Exception ex)
        {
            // Nothing awaits this task; without databases or background services nothing can work.
            services.GetService<ILogger<App>>()?.LogCritical(ex, "Starting the application failed");
            desktop.Shutdown(1);
        }
    }

    /// <summary>
    /// Delays the end of the application, once, while drafts of closed compose windows are still being saved, so quitting
    /// right after closing a window does not lose them. Waits at most 10 seconds.
    /// </summary>
    /// <param name="desktop">The desktop lifetime.</param>
    private void HoldShutdownForDraftSaves(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var held = false;
        desktop.ShutdownRequested += async (_, e) =>
        {
            if (held || services.GetService<IDialogService>() is not { HasPendingDraftSaves: true } dialogs)
            {
                return;
            }

            held = true;
            e.Cancel = true;
            await dialogs.WaitForPendingDraftSavesAsync(TimeSpan.FromSeconds(10));
            desktop.Shutdown();
        };
    }

    /// <summary>
    /// Creates the main window.
    /// </summary>
    /// <returns>The window.</returns>
    private MainWindow CreateMainWindow()
    {
        var window = new MainWindow
        {
            DataContext = services.GetRequiredService<MainWindowViewModel>(),
        };

        if (_applyMotion is { } applyMotion)
        {
            window.Activated += (_, _) => applyMotion();
        }

        // Attached here, before the tray handling, which hides the window while it is closing.
        if (services.GetService<IAppSettings>() is { } settings)
        {
            RememberWindowPlacement.Attach(window, settings, services.GetService<ILogger<RememberWindowPlacement>>());
            ReleaseWebViewWhenHidden.Attach(window, () => settings.ReleaseWebViewWhenHidden);
        }

        return window;
    }

    /// <summary>
    /// Makes a window the main window and the one shown on request.
    /// </summary>
    /// <param name="desktop">The desktop lifetime.</param>
    /// <param name="window">The window.</param>
    private void Adopt(IClassicDesktopStyleApplicationLifetime desktop, Window window)
    {
        desktop.MainWindow = window;
        _activator = new WindowActivator(window);
    }

    /// <summary>
    /// Makes the main window the main window, or, when the setting says so, keeps it hidden until something shows it
    /// (the tray icon, a second start, a new mail pop-up). The framework shows <c>MainWindow</c> on its own, so a hidden
    /// start leaves it unset until the window is first opened, and ends the application by itself when the window closes.
    /// </summary>
    /// <param name="desktop">The desktop lifetime.</param>
    /// <param name="window">The main window.</param>
    /// <returns><see langword="true"/> if the window was left hidden.</returns>
    internal bool AdoptMain(IClassicDesktopStyleApplicationLifetime desktop, MainWindow window)
    {
        if (services.GetService<IAppSettings>() is not { StartMinimized: true })
        {
            Adopt(desktop, window);
            return false;
        }

        _activator = new WindowActivator(window);
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        window.Closed += (_, _) => desktop.Shutdown();
        // The startup window may still be set although it is closed, so it is replaced.
        window.Opened += (_, _) => desktop.MainWindow = window;
        return true;
    }

    /// <summary>
    /// Makes a new main window the main window and starts everything that works beside it.
    /// </summary>
    /// <param name="desktop">The desktop lifetime.</param>
    /// <param name="window">The main window.</param>
    /// <returns><see langword="true"/> if the window was left hidden.</returns>
    private bool ShowMain(IClassicDesktopStyleApplicationLifetime desktop, MainWindow window)
    {
        var hidden = AdoptMain(desktop, window);

        // From now on the splash screen and the startup window are gone, so the application menu may act.
        if (_macApplicationMenu is not null)
        {
            _macApplicationMenu.IsReady = true;
        }

        if (window.DataContext is MainWindowViewModel viewModel)
        {
            // Something chosen in a message window shows in the main window, which may be behind it or in the tray.
            viewModel.ActivationRequested += (_, _) => _activator?.BringToFront();
        }

        KeepInTray(desktop, window);
        AnnounceNewMail(desktop, window);
        WatchForUpdates(desktop, window);
        return hidden;
    }

    /// <summary>
    /// Shows the current window when another instance was started, or when the macOS Dock icon is clicked.
    /// </summary>
    private void ShowWindowOnRequest()
    {
        services.GetService<SingleInstance>()?.SetActivationHandler(
            () => Dispatcher.UIThread.Post(() => _activator?.BringToFront()));

        // The installer asks the running instance to end before it replaces the files, the same way as "Quit" in the tray.
        services.GetService<SingleInstance>()?.SetQuitHandler(
            () => Dispatcher.UIThread.Post(() => (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown()));
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
        {
            activatable.Activated += (_, e) =>
            {
                if (e.Kind == ActivationKind.Reopen)
                {
                    _activator?.BringToFront();
                }
            };
        }
    }

    /// <summary>
    /// Adds the tray icon and lets closing the main window hide it, as long as the setting says so.
    /// </summary>
    /// <param name="desktop">The desktop lifetime.</param>
    /// <param name="window">The main window.</param>
    private void KeepInTray(IClassicDesktopStyleApplicationLifetime desktop, MainWindow window)
    {
        if (services.GetService<IAppSettings>() is not { } settings || window.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        var tray = new TrayViewModel(
            viewModel,
            services.GetRequiredService<ILocalizer>(),
            settings,
            () => _activator?.BringToFront(),
            () => desktop.Shutdown());
        var icon = new AvaloniaTrayIcon(this, tray);
        desktop.Exit += (_, _) =>
        {
            icon.Dispose();
            tray.Dispose();
        };
        CloseToTray.Attach(window, () => settings.CloseToTray);

        // The menu bar at the top of the screen exists on macOS only.
        if (OperatingSystem.IsMacOS())
        {
            var menuBar = new MacMenuBar(
                this,
                viewModel,
                services.GetRequiredService<ILocalizer>(),
                services.GetRequiredService<IDialogService>(),
                services.GetRequiredService<AppPaths>(),
                () => window.FocusSearch(),
                async uri =>
                {
                    if (TopLevel.GetTopLevel(window) is { } topLevel)
                    {
                        await topLevel.Launcher.LaunchUriAsync(uri);
                    }
                },
                window,
                services.GetService<ILogger<MacMenuBar>>());
            desktop.Exit += (_, _) => menuBar.Dispose();

            // The Dock icon shows the unread count and bounces for new mail.
            var dock = new MacDockIndicator(
                tray,
                services.GetRequiredService<ISyncEvents>(),
                services.GetRequiredService<IUiThread>(),
                new MacDockTile(services.GetService<ILogger<MacDockTile>>()),
                services.GetService<ILogger<MacDockIndicator>>());
            desktop.Exit += (_, _) => dock.Dispose();
        }
    }

    /// <summary>
    /// Shows a pop-up when new mail arrives; clicking it brings up the main window with all inboxes.
    /// </summary>
    /// <param name="desktop">The desktop lifetime.</param>
    /// <param name="window">The main window.</param>
    private void AnnounceNewMail(IClassicDesktopStyleApplicationLifetime desktop, MainWindow window)
    {
        if (services.GetService<IAppSettings>() is not { } settings || window.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        var notifier = new NewMailNotifier(
            services.GetRequiredService<ISyncEvents>(),
            settings,
            services.GetRequiredService<IRequestDispatcher>(),
            services.GetRequiredService<ILocalizer>(),
            services.GetRequiredService<IUiThread>(),
            new AvaloniaNewMailPresenter(),
            shown =>
            {
                _activator?.BringToFront();
                _ = viewModel.ShowMessageAsync(shown);
            },
            viewModel.RefreshAfterLocalChange,
            services.GetService<ILogger<NewMailNotifier>>(),
            services.GetService<IContactDirectory>());
        desktop.Exit += (_, _) => notifier.Dispose();
    }

    /// <summary>
    /// Looks for new versions while the application runs and offers them to the user.
    /// </summary>
    /// <param name="desktop">The desktop lifetime.</param>
    /// <param name="window">The main window.</param>
    private void WatchForUpdates(IClassicDesktopStyleApplicationLifetime desktop, MainWindow window)
    {
        if (services.GetService<IUpdateService>() is not { IsSupported: true } updates)
        {
            return;
        }

        var notifier = new UpdateNotifier(
            updates,
            services.GetRequiredService<ILocalizer>(),
            services.GetRequiredService<IDialogService>(),
            new AvaloniaUpdateNoticePresenter(),
            () => window is { IsVisible: true, WindowState: not WindowState.Minimized },
            // Posted: the request comes from inside the update flow, which finishes before the windows close.
            () => Dispatcher.UIThread.Post(() => desktop.Shutdown()),
            services.GetService<ILogger<UpdateNotifier>>());
        desktop.Exit += (_, _) => notifier.Dispose();
        _ = notifier.RunAsync();
    }

    /// <summary>
    /// Creates the window that prepares the databases and then hands over to the main window.
    /// </summary>
    /// <param name="desktop">The desktop lifetime.</param>
    /// <param name="pending">Starts the application once the databases are ready.</param>
    /// <returns>The window.</returns>
    private StartupWindow CreateStartupWindow(IClassicDesktopStyleApplicationLifetime desktop, AppStartup pending)
    {
        var viewModel = new StartupViewModel(
            services.GetRequiredService<IDatabaseProtection>(),
            services.GetRequiredService<ILocalizer>(),
            services.GetRequiredService<IDialogService>(),
            services.GetRequiredService<IUiThread>(),
            AccountNameAsync,
            services.GetService<ILogger<StartupViewModel>>());
        var window = new StartupWindow { DataContext = viewModel };
        viewModel.QuitRequested += (_, _) => desktop.Shutdown();
        viewModel.Completed += async (_, _) =>
        {
            try
            {
                await Task.Run(() => pending.StartAsync());
                var main = CreateMainWindow();

                // The main window takes over first, so closing the startup window does not end the application.
                if (!ShowMain(desktop, main))
                {
                    main.Show();
                }

                window.Close();
            }
            catch (Exception ex)
            {
                // An event handler must not throw; without databases or background services nothing can work.
                services.GetService<ILogger<App>>()?.LogCritical(ex, "Starting the application failed");
                desktop.Shutdown(1);
            }
        };
        window.Opened += (_, _) => viewModel.RunCommand.Execute(null);
        return window;
    }

    /// <summary>
    /// Reads the address of an account from the global store.
    /// </summary>
    /// <param name="accountId">The account.</param>
    /// <returns>The address, or <see langword="null"/> when the account is unknown.</returns>
    private async Task<string?> AccountNameAsync(Guid accountId)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<GlobalDbContext>().Accounts
            .AsNoTracking()
            .Where(a => a.Id == accountId)
            .Select(a => a.EmailAddress)
            .FirstOrDefaultAsync();
    }
}
