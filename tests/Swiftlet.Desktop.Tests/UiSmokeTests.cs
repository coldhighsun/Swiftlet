using System.Reflection;
using AwesomeAssertions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using Swiftlet.Desktop.Controls;
using Swiftlet.Desktop.Hosting;
using Swiftlet.Desktop.Localization;
using Swiftlet.Desktop.Services;
using Swiftlet.Desktop.Settings;
using Swiftlet.Desktop.ViewModels;
using Swiftlet.Desktop.ViewModels.Compose;
using Swiftlet.Desktop.ViewModels.Contacts;
using Swiftlet.Desktop.ViewModels.Main;
using Swiftlet.Desktop.ViewModels.Settings;
using Swiftlet.Desktop.ViewModels.Update;
using Swiftlet.Desktop.Views;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Configures the headless Avalonia platform used by the UI smoke tests.
/// </summary>
public static class HeadlessEntry
{
    /// <summary>
    /// Builds the application with the Skia headless platform so frames can be rendered.
    /// </summary>
    /// <returns>The app builder.</returns>
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure(() => new App(new ServiceCollection().BuildServiceProvider()))
            .WithInterFont()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }
}

/// <summary>
/// Loads the real windows in a headless Avalonia session to verify the XAML, compiled bindings and layout work together.
/// Set <c>SWIFTLET_UI_SNAPSHOT_DIR</c> to also write PNG snapshots of the rendered windows.
/// </summary>
public class UiSmokeTests
{
    /// <summary>
    /// The shared headless session; Avalonia can only be initialized once per process.
    /// </summary>
    internal static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(HeadlessEntry));

    /// <summary>
    /// Runs an asynchronous test body on the UI thread and waits for all of it. Passing an async lambda straight to
    /// <see cref="HeadlessUnitTestSession.Dispatch{TResult}(Func{TResult}, CancellationToken)"/> only starts it, so a
    /// failed assertion would be lost; returning a value selects the overload that awaits.
    /// </summary>
    /// <param name="body">The test body.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes with <see langword="true"/> when the body has completed.</returns>
    private static Task<bool> DispatchAsync(Func<Task> body, CancellationToken cancellationToken)
    {
        return Session.Dispatch(
            async () =>
            {
                await body();
                return true;
            },
            cancellationToken);
    }

    /// <summary>
    /// Renders a window and optionally saves a snapshot.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <param name="name">The snapshot file name without extension.</param>
    /// <param name="language">The UI language preference applied before showing the window.</param>
    private static void Render(Window window, string name, string language = "zh-Hans")
    {
        LocalizationManager.Instance.SetPreference(language);
        window.Show();
        Snapshot(window, name);
    }

    /// <summary>
    /// Renders pending changes and optionally saves a snapshot.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <param name="name">The snapshot file name without extension.</param>
    private static void Snapshot(Window window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var directory = Environment.GetEnvironmentVariable("SWIFTLET_UI_SNAPSHOT_DIR");
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
            window.CaptureRenderedFrame()?.Save(Path.Combine(directory, $"{name}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
    }

    /// <summary>
    /// Verifies a hidden main window that took over from the startup window becomes the main window once it is shown,
    /// although the closed startup window was the main window before.
    /// </summary>
    [Fact]
    public async Task AdoptMain_HiddenAfterStartupWindow_BecomesMainWindowWhenShown()
    {
        await DispatchAsync(
            () =>
            {
                var settings = new FakeAppSettings();
                settings.SetStartMinimized(true);
                using var services = new ServiceCollection().AddSingleton<IAppSettings>(settings).BuildServiceProvider();
                using var desktop = new ClassicDesktopStyleApplicationLifetime();
                var startup = new Window();
                desktop.MainWindow = startup;
                startup.Show();
                var window = new MainWindow();

                var hidden = new App(services).AdoptMain(desktop, window);
                startup.Close();
                window.Show();

                hidden.Should().BeTrue();
                desktop.MainWindow.Should().BeSameAs(window);
                window.Close();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies showing a window that was hidden in the tray does not load the data again.
    /// </summary>
    [Fact]
    public async Task MainWindow_HiddenAndShownAgain_InitializesOnce()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario(hasAccount: false);
                var window = new MainWindow { DataContext = scenario.ViewModel };
                var activator = new WindowActivator(window);
                window.Show();
                await scenario.ViewModel.WhenIdleAsync();

                window.Hide();
                window.WindowState = WindowState.Minimized;
                activator.BringToFront();
                Dispatcher.UIThread.RunJobs();

                window.IsVisible.Should().BeTrue();
                window.WindowState.Should().Be(WindowState.Normal);
                scenario.Dialogs.AddAccountCalls.Should().Be(1);
                window.Close();

                // A closed window cannot be shown again, so a late request is ignored.
                activator.BringToFront();
                window.IsVisible.Should().BeFalse();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the window is hidden by <see cref="Window.Close()"/>, which is what the close button of the merged
    /// title bar calls.
    /// </summary>
    [Fact]
    public async Task CloseToTray_CloseCalled_HidesWindow()
    {
        await DispatchAsync(
            () =>
            {
                var window = new Window();
                var closed = false;
                window.Closed += (_, _) => closed = true;
                CloseToTray.Attach(window, () => true);
                window.Show();

                window.Close();

                closed.Should().BeFalse();
                window.IsVisible.Should().BeFalse();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies quitting the application ends a window that is set to stay in the tray, shown or hidden there.
    /// </summary>
    /// <param name="isHidden">Whether the window is in the tray when the application quits.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CloseToTray_ApplicationShutdown_Closes(bool isHidden)
    {
        await DispatchAsync(
            () =>
            {
                using var desktop = new ClassicDesktopStyleApplicationLifetime();

                // The framework calls this when it starts a lifetime; only then does the lifetime know the windows.
                typeof(ClassicDesktopStyleApplicationLifetime)
                    .GetMethod("SubscribeGlobalEvents", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(desktop, null);
                var window = new Window();
                var closed = false;
                window.Closed += (_, _) => closed = true;
                CloseToTray.Attach(window, () => true);
                window.Show();
                if (isHidden)
                {
                    window.Close();
                }

                desktop.Shutdown();

                closed.Should().BeTrue();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies a window moved and resized comes back there after being hidden in the tray, even when it was moved
    /// while hidden, and the placement is saved.
    /// </summary>
    [Fact]
    public async Task WindowPlacement_ClosedToTrayAndShownAgain_RestoresBounds()
    {
        await DispatchAsync(
            () =>
            {
                var settings = new FakeAppSettings();
                var window = new Window { Width = 1000, Height = 700 };
                RememberWindowPlacement.Attach(window, settings);
                window.Show();
                window.Position = new PixelPoint(120, 80);
                window.Width = 900;
                window.Height = 600;
                Dispatcher.UIThread.RunJobs();

                window.Hide();
                window.Position = new PixelPoint(5, 5);
                window.Width = 400;
                Dispatcher.UIThread.RunJobs();
                window.Show();
                Dispatcher.UIThread.RunJobs();

                window.Position.Should().Be(new PixelPoint(120, 80));
                window.ClientSize.Should().Be(new Size(900, 600));
                window.Close();
                settings.MainWindowPlacement.Should().Be(new Swiftlet.Desktop.Settings.WindowPlacement(120, 80, 900, 600, false));
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the saved placement is applied the first time, and a maximized window is saved with the bounds it
    /// returns to.
    /// </summary>
    [Fact]
    public async Task WindowPlacement_SavedMaximized_AppliesAndKeepsNormalBounds()
    {
        await DispatchAsync(
            () =>
            {
                var saved = new Swiftlet.Desktop.Settings.WindowPlacement(60, 40, 900, 600, true);
                var settings = new FakeAppSettings { MainWindowPlacement = saved };
                var window = new Window { Width = 1000, Height = 700 };

                RememberWindowPlacement.Attach(window, settings);
                window.Position.Should().Be(new PixelPoint(60, 40));
                window.Width.Should().Be(900);
                window.Show();
                Dispatcher.UIThread.RunJobs();

                window.WindowState.Should().Be(WindowState.Maximized);
                window.Close();
                settings.MainWindowPlacement.Should().Be(saved);
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies a placement that cannot be saved does not stop the window from closing.
    /// </summary>
    [Fact]
    public async Task WindowPlacement_SaveFails_WindowStillCloses()
    {
        await DispatchAsync(
            () =>
            {
                var settings = new FakeAppSettings { Failure = new IOException("disk full") };
                var window = new Window { Width = 900, Height = 600 };
                var closed = false;
                window.Closed += (_, _) => closed = true;
                RememberWindowPlacement.Attach(window, settings);
                window.Show();
                Dispatcher.UIThread.RunJobs();

                window.Close();

                closed.Should().BeTrue();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the tray icon carries the menu and follows the language.
    /// </summary>
    [Fact]
    public async Task TrayIcon_Created_HasMenuInTheCurrentLanguage()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                await scenario.StartAsync();
                using var viewModel = new TrayViewModel(scenario.ViewModel, scenario.Localizer, new FakeAppSettings(), () => { }, () => { });
                using var tray = new AvaloniaTrayIcon(Avalonia.Application.Current!, viewModel);
                var items = tray.Icon.Menu!.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator).ToList();

                items.Select(i => i.Header).Should().Equal("打开 Swiftlet", "写邮件", "同步全部账户", "设置", "退出");
                tray.Icon.ToolTipText.Should().Be(viewModel.ToolTipText);
                tray.Icon.Command.Should().BeSameAs(viewModel.OpenCommand);

                scenario.Localizer.SetPreference("en");

                items.Select(i => i.Header).Should().Equal("Open Swiftlet", "Compose", "Sync all accounts", "Settings", "Quit");
                tray.Icon.ToolTipText.Should().StartWith("Swiftlet - Unread: 2");
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the macOS menu bar has the planned menus and follows the language.
    /// </summary>
    [Fact]
    public async Task MacMenuBar_Created_HasMenusInTheCurrentLanguage()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                await scenario.StartAsync();
                var focused = false;
                var opened = new List<string>();
                var window = new Window();
                using (var menuBar = new MacMenuBar(
                    Avalonia.Application.Current!,
                    scenario.ViewModel,
                    scenario.Localizer,
                    scenario.Dialogs,
                    new AppPaths("/data"),
                    () => focused = true,
                    uri =>
                    {
                        opened.Add(uri.AbsoluteUri);
                        return Task.CompletedTask;
                    },
                    window))
                {
                    static List<string?> Titles(NativeMenu menu) =>
                        [.. menu.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator).Select(i => i.Header)];

                    static List<NativeMenuItem> Entries(NativeMenu menu, int index) =>
                        [.. menu.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator).ElementAt(index).Menu!.Items
                            .OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator)];

                    var windowMenu = menuBar.WindowMenu!;

                    // The order of the platform: the app's own menu comes between View and Window.
                    Titles(windowMenu).Should().Equal("文件", "编辑", "显示", "邮件", "窗口", "帮助");
                    Entries(windowMenu, 0).Select(i => i.Header).Should().Equal("写邮件", "添加账号…", "通讯录…", "管理标签…", "同步全部账户", "关闭窗口");
                    Entries(windowMenu, 1).Select(i => i.Header).Should().Equal("撤销", "重做", "剪切", "拷贝", "粘贴", "全选");
                    Entries(windowMenu, 2).Select(i => i.Header).Should().Equal("刷新", "搜索", "搜索条件", "进入全屏幕");
                    Entries(windowMenu, 3).Select(i => i.Header).Should().Equal("回复", "转发", "加星标/取消星标", "标记为未读", "归档", "删除", "AI 分类…");
                    Entries(windowMenu, 4).Select(i => i.Header).Should().Equal("最小化", "缩放", "前置全部窗口");
                    Entries(windowMenu, 5).Select(i => i.Header).Should().Equal("项目主页", "反馈问题", "隐私政策", "许可证（MIT）", "打开日志目录", "打开数据目录");

                    // No message is selected, so the entries that act on one are disabled.
                    Entries(windowMenu, 3)[0].Command!.CanExecute(null).Should().BeFalse();

                    // The edit entries have no shortcut of their own, so the keys keep reaching the focused control.
                    Entries(windowMenu, 1).Should().OnlyContain(i => i.Gesture == null);

                    // Nothing that can be edited has the focus, so the edit entries have nothing to act on.
                    Entries(windowMenu, 1).Should().OnlyContain(i => !i.Command!.CanExecute(null));

                    var view = Entries(windowMenu, 2);
                    view[1].Command!.CanExecute(null).Should().BeTrue();
                    view[1].Command!.Execute(null);
                    Dispatcher.UIThread.RunJobs();
                    focused.Should().BeTrue();

                    var help = Entries(windowMenu, 5);
                    help[2].Command!.Execute(null);
                    help[3].Command!.Execute(null);
                    opened.Should().Equal(
                        "https://github.com/coldhighsun/Swiftlet/blob/main/PRIVACY.md",
                        "https://github.com/coldhighsun/Swiftlet/blob/main/LICENSE");

                    var gestures = windowMenu.Items.OfType<NativeMenuItem>()
                        .SelectMany(m => m.Menu?.Items.OfType<NativeMenuItem>() ?? [m])
                        .Select(m => m.Gesture)
                        .Where(g => g is not null)
                        .Select(g => g!.ToString())
                        .ToList();
                    gestures.Should().OnlyHaveUniqueItems();

                    scenario.Localizer.SetPreference("en");

                    Titles(windowMenu).Should().Equal("File", "Edit", "View", "Message", "Window", "Help");
                    Entries(windowMenu, 2).Select(i => i.Header).Should().Equal("Refresh", "Search", "Search Conditions", "Enter Full Screen");
                }

            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the full screen entry acts on the main window and is named after what it would do to it.
    /// </summary>
    [Fact]
    public async Task MacMenuBar_FullScreenEntry_TogglesTheMainWindowAndFollowsItsState()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                await scenario.StartAsync();
                var window = new Window { Width = 400, Height = 300 };
                using var menuBar = new MacMenuBar(
                    Avalonia.Application.Current!,
                    scenario.ViewModel,
                    scenario.Localizer,
                    scenario.Dialogs,
                    new AppPaths("/data"),
                    () => { },
                    _ => Task.CompletedTask,
                    window);
                window.Show();
                var item = menuBar.WindowMenu!.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator).ElementAt(2)
                    .Menu!.Items.OfType<NativeMenuItem>().Last();
                item.Header.Should().Be("进入全屏幕");

                item.Command!.Execute(null);
                Dispatcher.UIThread.RunJobs();

                window.WindowState.Should().Be(WindowState.FullScreen);
                item.Header.Should().Be("退出全屏幕");

                item.Command!.Execute(null);
                Dispatcher.UIThread.RunJobs();

                window.WindowState.Should().Be(WindowState.Normal);
                item.Header.Should().Be("进入全屏幕");
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the application menu has its entries, enables them only when ready, and follows the language.
    /// </summary>
    [Fact]
    public async Task MacApplicationMenu_Created_HasEntriesThatWaitForTheMainWindow()
    {
        await DispatchAsync(
            () =>
            {
                var localizer = new LocalizationManager(System.Globalization.CultureInfo.InvariantCulture, LocalizationManager.SimplifiedChinese);
                var application = Avalonia.Application.Current!;
                var previous = NativeMenu.GetMenu(application);
                var opened = 0;
                var about = 0;
                try
                {
                    var menu = new MacApplicationMenu(application, localizer, () => opened++, () => about++);
                    var items = menu.Menu.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator).ToList();

                    // About comes first and alone in its group, as the platform lists it.
                    items.Select(i => i.Header).Should().Equal("关于 Swiftlet", "设置…", "关闭窗口", "最小化");
                    menu.Menu.Items[1].Should().BeOfType<NativeMenuItemSeparator>();
                    items[1].Gesture.Should().Be(new KeyGesture(Key.OemComma, KeyModifiers.Meta));
                    items.Skip(1).Select(i => i.Gesture!.ToString()).Should().OnlyHaveUniqueItems();
                    NativeMenu.GetMenu(application).Should().BeSameAs(menu.Menu);

                    // The splash screen and the startup window must not be closed or covered by a dialog.
                    items.Should().OnlyContain(i => !i.Command!.CanExecute(null));
                    items[1].Command!.Execute(null);
                    items[0].Command!.Execute(null);
                    opened.Should().Be(0);
                    about.Should().Be(0);

                    menu.IsReady = true;

                    items.Should().OnlyContain(i => i.Command!.CanExecute(null));
                    items[1].Command!.Execute(null);
                    items[0].Command!.Execute(null);
                    opened.Should().Be(1);
                    about.Should().Be(1);

                    localizer.SetPreference("en");
                    items.Select(i => i.Header).Should().Equal("About Swiftlet", "Settings…", "Close Window", "Minimize");
                }
                finally
                {
                    NativeMenu.SetMenu(application, previous!);
                }

                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the search entries are disabled while a page without a search box is shown.
    /// </summary>
    [Fact]
    public async Task MacMenuBar_InfoPageShown_DisablesSearchEntries()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                await scenario.StartAsync();
                using var menuBar = new MacMenuBar(
                    Avalonia.Application.Current!,
                    scenario.ViewModel,
                    scenario.Localizer,
                    scenario.Dialogs,
                    new AppPaths("/data"),
                    () => { },
                    _ => Task.CompletedTask,
                    new Window());
                var view = menuBar.WindowMenu!.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator).ElementAt(2)
                    .Menu!.Items.OfType<NativeMenuItem>().ToList();
                var changed = 0;
                view[1].Command!.CanExecuteChanged += (_, _) => changed++;

                scenario.ViewModel.SelectedNode = scenario.ViewModel.Accounts[0];

                view[1].Command!.CanExecute(null).Should().BeFalse();
                view[2].Command!.CanExecute(null).Should().BeFalse();
                changed.Should().BeGreaterThan(0);
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the icon changes its picture with the unread mail and blinks only in that style.
    /// </summary>
    [Fact]
    public async Task TrayIcon_UnreadMail_ShowsDotOrBlinks()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                var settings = new FakeAppSettings();
                using var viewModel = new TrayViewModel(scenario.ViewModel, scenario.Localizer, settings, () => { }, () => { });
                using var tray = new AvaloniaTrayIcon(Avalonia.Application.Current!, viewModel);
                tray.Icon.Icon.Should().BeSameAs(tray.NormalImage);

                await scenario.StartAsync();

                tray.Icon.Icon.Should().BeSameAs(tray.UnreadImage);
                tray.IsBlinking.Should().BeFalse();

                settings.SetTrayUnreadStyle("blink");

                tray.IsBlinking.Should().BeTrue();
                tray.Icon.Icon.Should().BeSameAs(tray.UnreadImage);
                tray.Blink();
                tray.Icon.Icon.Should().BeSameAs(tray.NormalImage);
                tray.Blink();
                tray.Icon.Icon.Should().BeSameAs(tray.UnreadImage);

                tray.Blink();
                viewModel.Indicator = TrayIndicator.None;

                tray.IsBlinking.Should().BeFalse();
                tray.Icon.Icon.Should().BeSameAs(tray.NormalImage);
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the settings open on their own while the main window is not on screen, only once, and again after closing.
    /// </summary>
    /// <param name="minimized">Whether the main window is minimized rather than hidden.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShowSettings_MainWindowNotOnScreen_OpensOneStandaloneWindow(bool minimized)
    {
        await DispatchAsync(
            async () =>
            {
                var created = new List<SettingsViewModel>();
                var services = new ServiceCollection()
                    .AddTransient(_ =>
                    {
                        var viewModel = new SettingsViewModel(new FakeAppSettings(), TestLocalizer.English(), new FakeRemoteImageRules());
                        created.Add(viewModel);
                        return viewModel;
                    })
                    .BuildServiceProvider();
                var dialogs = new AvaloniaDialogService(services);
                var main = new Window();
                if (minimized)
                {
                    main.Show();
                    main.WindowState = WindowState.Minimized;
                }

                var first = dialogs.ShowSettingsAsync(main);
                var again = dialogs.ShowSettingsAsync(main);

                again.IsCompletedSuccessfully.Should().BeTrue("the open window is only brought to the front");
                first.IsCompleted.Should().BeFalse();
                created.Should().ContainSingle();
                main.IsVisible.Should().Be(minimized);

                created[0].CloseCommand.Execute(null);
                await first;
                var next = dialogs.ShowSettingsAsync(main);

                created.Should().HaveCount(2);
                created[1].CloseCommand.Execute(null);
                await next;
                main.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the main window binds the folder tree, message list and reading pane.
    /// </summary>
    [Fact]
    public async Task MainWindow_WithSelectedMessage_ShowsTreeListAndReader()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Messages[1].AddAttachment("quarterly-report.pdf", "application/pdf", 1_250_000);
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                scenario.ViewModel.StatusText = "同步完成，1 封新邮件";

                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window");

                window.GetVisualDescendants().OfType<TreeView>().Single().ItemCount.Should().Be(3, "the unified inbox, the account and the label section");
                window.GetVisualDescendants().OfType<ListBox>().Single().ItemCount.Should().Be(2);
                var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                texts.Should().Contain("Hello 2");
                texts.Should().Contain(t => t != null && t.Contains("line one", StringComparison.Ordinal));
                window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Text == "选择一封邮件阅读")
                    .Should().OnlyContain(t => !t.IsEffectivelyVisible);
                UiQueries.ButtonCaptions(window).Should().Contain(c => c != null && c.Contains("quarterly-report.pdf", StringComparison.Ordinal));
                var attachment = scenario.ViewModel.Messages[0].Attachments[0];
                var buttons = window.GetVisualDescendants().OfType<Button>().Where(b => b.DataContext == attachment).ToList();
                buttons.Should().HaveCount(2);
                var open = buttons.Single(b => b.Classes.Contains("attachment"));
                open.Command.Should().BeSameAs(attachment.OpenCommand);
                open.Cursor?.ToString().Should().Be("Hand");
                var download = buttons.Single(b => !b.Classes.Contains("attachment"));
                download.Command.Should().BeSameAs(attachment.SaveCommand);
                Avalonia.Automation.AutomationProperties.GetName(download).Should().Be("下载附件");
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the unified inbox item of the real tree starts folded when it was left folded, and that unfolding it there is saved.
    /// </summary>
    [Fact]
    public async Task MainWindow_UnifiedInboxLeftFolded_StartsFoldedAndSavesUnfold()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario(unifiedInboxCollapsed: true);
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-unified-inbox-folded");
                var item = window.GetVisualDescendants().OfType<TreeViewItem>()
                    .Single(i => i.DataContext is UnifiedInboxNodeViewModel);
                item.IsExpanded.Should().BeFalse();
                scenario.SidebarTreeState.UnifiedInboxSaves.Should().Be(0);

                item.IsExpanded = true;
                Dispatcher.UIThread.RunJobs();

                scenario.SidebarTreeState.IsUnifiedInboxCollapsed.Should().BeFalse();
                scenario.SidebarTreeState.UnifiedInboxSaves.Should().Be(1);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies very many attachments scroll in a limited area instead of pushing the body out of sight, and that the
    /// next message starts at the top again.
    /// </summary>
    [Fact]
    public async Task MainWindow_ManyAttachments_ScrollInLimitedHeight()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                for (var i = 1; i <= 30; i++)
                {
                    scenario.Messages[0].AddAttachment($"older-{i}.pdf", "application/pdf", 1000);
                    scenario.Messages[1].AddAttachment($"report-{i}.pdf", "application/pdf", 1000);
                }

                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-many-attachments");

                var list = AttachmentScroller(window);
                list.Bounds.Height.Should().BeLessThanOrEqualTo(76).And.BeGreaterThan(60);
                list.Extent.Height.Should().BeGreaterThan(list.Viewport.Height);
                window.GetVisualDescendants().OfType<ScrollViewer>().Single(v => v.Content is SelectableTextBlock)
                    .Bounds.Height.Should().BeGreaterThan(300);

                list.Offset = new Avalonia.Vector(0, 200);
                window.UpdateLayout();
                list.Offset.Y.Should().Be(200);
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[1];
                await scenario.ViewModel.WhenIdleAsync();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                AttachmentScroller(window).Offset.Y.Should().Be(0);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies a single attachment takes only the height it needs.
    /// </summary>
    [Fact]
    public async Task MainWindow_OneAttachment_DoesNotScroll()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Messages[1].AddAttachment("report.pdf", "application/pdf", 1000);
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-one-attachment");

                var list = AttachmentScroller(window);
                list.Bounds.Height.Should().BeLessThan(70);
                list.Extent.Height.Should().BeLessThanOrEqualTo(list.Viewport.Height);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies a double click on a message row asks for the window of that message, and a single click does not.
    /// </summary>
    [Fact]
    public async Task MainWindow_DoubleClickMessage_OpensMessageWindow()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-double-click");
                var row = window.GetVisualDescendants().OfType<ListBox>().Single()
                    .GetVisualDescendants().OfType<ListBoxItem>().ElementAt(1);
                var point = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;

                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                await scenario.ViewModel.WhenIdleAsync();
                scenario.Dialogs.MessageWindows.Should().BeEmpty();

                // The first click did the slow work (selecting and loading the message), which on a slow machine can
                // take longer than the system double-click time. Two more clicks on the now selected row cost almost
                // nothing, so exactly one of them completes a double click whatever the earlier click count was.
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                await scenario.ViewModel.WhenIdleAsync();

                scenario.Dialogs.MessageWindows.Should().ContainSingle()
                    .Which.Item.Should().BeSameAs(scenario.ViewModel.Messages[1]);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the message window shows the whole message with its actions and without the AI panel, and Escape closes it.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="dark">Whether the dark theme is used.</param>
    [Theory]
    [InlineData("zh-Hans", false)]
    [InlineData("en", true)]
    public async Task MessageWindow_Shown_DisplaysMessageAndClosesOnEscape(string language, bool dark)
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Messages[1].AddAttachment("report.pdf", "application/pdf", 1000);
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                scenario.ViewModel.OpenMessageWindow(scenario.ViewModel.Messages[0]);
                var window = new MessageWindow { DataContext = scenario.Dialogs.MessageWindows.Single() };
                var closed = false;
                window.Closed += (_, _) => closed = true;
                var application = Avalonia.Application.Current!;
                application.RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
                try
                {
                    Render(window, $"message-window-{language}", language);
                }
                finally
                {
                    // The snapshot is taken; the checks below do not depend on the theme.
                    application.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
                }

                window.WindowState.Should().Be(WindowState.Maximized);
                window.Title.Should().Be("Hello 2");
                window.GetVisualDescendants().OfType<ScrollViewer>().Single(v => v.Name == "AttachmentScroller")
                    .IsVisible.Should().BeTrue();
                window.GetVisualDescendants().OfType<AiPanel>().Single().IsVisible.Should().BeFalse();
                UiQueries.ExpandReaderActions(window);
                window.GetVisualDescendants().OfType<Button>()
                    .Select(AutomationProperties.GetName)
                    .Should().Contain(language == "en"
                        ? ["Reply", "Forward", "Archive", "Delete"]
                        : ["回复", "转发", "归档", "删除"]);

                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();

                closed.Should().BeTrue();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Finds the scrolling area of the attachments in the reading pane.
    /// </summary>
    /// <param name="window">The main window.</param>
    /// <returns>The scroll viewer.</returns>
    private static ScrollViewer AttachmentScroller(MainWindow window)
    {
        return window.GetVisualDescendants().OfType<ScrollViewer>().Single(v => v.Name == "AttachmentScroller");
    }

    /// <summary>
    /// Verifies the reading pane hosts the HTML view (and hides the plain-text body) for a message with an HTML body.
    /// </summary>
    [Fact]
    public async Task MainWindow_HtmlMessageSelected_ShowsHtmlBodyView()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<p>rich</p>");
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();

                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-html");

                var htmlView = window.GetVisualDescendants().OfType<Swiftlet.Desktop.Controls.HtmlBodyView>().Single();
                htmlView.IsVisible.Should().BeTrue();
                htmlView.Document.Should().Contain("<p>rich</p>");
                window.GetVisualDescendants().OfType<ScrollViewer>().Single(v => v.Content is SelectableTextBlock).IsVisible.Should().BeFalse();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies switching between messages keeps one HTML view in the window, because recreating it would flash, and
    /// that the view is white like the mail page, which is what shows while the web view is still being resized.
    /// </summary>
    [Fact]
    public async Task MainWindow_SwitchingMessages_KeepsOneWhiteHtmlView()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Messages[0] = TestData.Message(scenario.Account, scenario.Inbox, 1, "Hello 1", html: "<p>first</p>");
                scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<p>second</p>");
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var htmlView = window.GetVisualDescendants().OfType<Swiftlet.Desktop.Controls.HtmlBodyView>().Single();
                var firstDocument = htmlView.Document;
                var detached = 0;
                htmlView.DetachedFromVisualTree += (_, _) => detached++;

                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[1];
                await scenario.ViewModel.WhenIdleAsync();
                Dispatcher.UIThread.RunJobs();

                window.GetVisualDescendants().OfType<Swiftlet.Desktop.Controls.HtmlBodyView>().Single()
                    .Should().BeSameAs(htmlView);
                detached.Should().Be(0);
                htmlView.Document.Should().NotBe(firstDocument);
                htmlView.Background.Should().Be(Avalonia.Media.Brushes.White);
                htmlView.Child.Should().BeOfType<NativeWebView>().Which.Background.Should().Be(Avalonia.Media.Brushes.White);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies attachments sit below the body and leave its top edge where it is: a moving top edge would shift the
    /// previous message, which stays on screen until the web view has painted the next one.
    /// </summary>
    [Fact]
    public async Task MainWindow_SwitchingToMessageWithAttachments_KeepsTheBodyTop()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Messages[0] = TestData.Message(scenario.Account, scenario.Inbox, 1, "Hello 1", html: "<p>first</p>");
                scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<p>second</p>");
                scenario.Messages[1].AddAttachment("report.pdf", "application/pdf", 1000);
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages.Single(m => !m.HasAttachments);
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var htmlView = window.GetVisualDescendants().OfType<Swiftlet.Desktop.Controls.HtmlBodyView>().Single();
                var top = htmlView.TranslatePoint(default, window)!.Value.Y;

                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages.Single(m => m.HasAttachments);
                await scenario.ViewModel.WhenIdleAsync();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                var attachments = AttachmentScroller(window);
                attachments.IsVisible.Should().BeTrue();
                htmlView.TranslatePoint(default, window)!.Value.Y.Should().Be(top);
                attachments.TranslatePoint(default, window)!.Value.Y.Should()
                    .BeGreaterThanOrEqualTo(top + htmlView.Bounds.Height);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies hiding the window gives up the web view only when the setting says so, and showing creates it again.
    /// </summary>
    /// <param name="enabled">Whether the setting is on.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReleaseWebViewWhenHidden_WindowHiddenAndShown_ReleasesAndRestoresWebView(bool enabled)
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<p>rich</p>");
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Swiftlet.Desktop.Hosting.ReleaseWebViewWhenHidden.Attach(window, () => enabled);
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var htmlView = window.GetVisualDescendants().OfType<Swiftlet.Desktop.Controls.HtmlBodyView>().Single();
                htmlView.HasWebView.Should().BeTrue();

                window.Hide();
                Dispatcher.UIThread.RunJobs();

                htmlView.HasWebView.Should().Be(!enabled);

                window.Show();
                Dispatcher.UIThread.RunJobs();

                htmlView.HasWebView.Should().BeTrue();
                htmlView.Document.Should().Contain("<p>rich</p>");
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies a view first created inside a window that is still hidden has no web view until the window is shown.
    /// </summary>
    [Fact]
    public async Task ReleaseWebViewWhenHidden_ViewCreatedWhileHidden_HasNoWebViewUntilShown()
    {
        await DispatchAsync(
            () =>
            {
                var window = new Window();
                Swiftlet.Desktop.Hosting.ReleaseWebViewWhenHidden.Attach(window, () => true);
                var htmlView = new Swiftlet.Desktop.Controls.HtmlBodyView();

                window.Content = htmlView;

                htmlView.HasWebView.Should().BeFalse();
                window.Show();
                Dispatcher.UIThread.RunJobs();
                htmlView.HasWebView.Should().BeTrue();
                window.Close();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies every visible label of the main window follows a runtime language switch, without recreating the window.
    /// </summary>
    [Fact]
    public async Task MainWindow_LanguageSwitchedAtRuntime_RelabelsControls()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-zh");
                var buttons = () => UiQueries.ButtonCaptions(window);
                var labels = () => window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                buttons().Should().Contain("写邮件").And.Contain("同步");
                labels().Should().Contain("发件人：");

                LocalizationManager.Instance.SetPreference("en");
                scenario.Localizer.SetPreference("en");
                Snapshot(window, "main-window-en");

                buttons().Should().Contain("Compose").And.Contain("Sync").And.NotContain("写邮件");
                labels().Should().Contain("From:").And.Contain("Inbox").And.NotContain("发件人：");
                window.GetVisualDescendants().OfType<TextBox>().Select(t => t.PlaceholderText)
                    .Should().Contain("Search mail");
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the dialogs render in English.
    /// </summary>
    [Fact]
    public async Task Dialogs_English_ShowEnglishLabels()
    {
        await Session.Dispatch(
            () =>
            {
                var localizer = TestLocalizer.English();
                var addAccount = new AddAccountWindow { DataContext = new AddAccountViewModel(new FakeDispatcher(), localizer) { Email = "me@corp.example" } };
                Render(addAccount, "add-account-en", "en");
                addAccount.Title.Should().Be("Add mail account");
                addAccount.GetVisualDescendants().OfType<Button>().Select(b => b.Content as string)
                    .Should().Contain("Server settings").And.Contain("Cancel").And.Contain("Add")
                    .And.Contain("Sign in with Microsoft");
                addAccount.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content as string)
                    .Should().NotContain("Sign in with Google");
                addAccount.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).Should().Contain("or use a password");
                addAccount.Close();

                var account = TestData.Account();
                var request = new ComposeRequest(ComposeMode.New, account.Id, string.Empty, string.Empty, string.Empty, null);
                var compose = new ComposeWindow { DataContext = new ComposeViewModel(new FakeDispatcher(), new FakeDialogService(), localizer, [account], request) };
                Render(compose, "compose-en", "en");
                compose.Title.Should().Be("New message");
                compose.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)
                    .Should().Contain("To").And.Contain("Subject");
                compose.GetVisualDescendants().OfType<Button>().Select(b => b.Content as string)
                    .Should().Contain("Send").And.Contain("Add attachment…");
                compose.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the startup window explains a lost key and offers the reset, in both languages.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="reset">The expected reset button text.</param>
    [Theory]
    [InlineData("en", "Reset local data…")]
    [InlineData("zh-Hans", "重置本地数据…")]
    public async Task StartupWindow_KeyLost_ShowsResetButton(string language, string reset)
    {
        await DispatchAsync(
            async () =>
            {
                var protection = new FakeDatabaseProtection();
                protection.Results.Enqueue(new Swiftlet.Infrastructure.Persistence.Encryption.DatabaseProtectionResult(
                    Swiftlet.Infrastructure.Persistence.Encryption.DatabaseProtectionProblem.KeyLost));
                var localizer = language == "en" ? TestLocalizer.English() : TestLocalizer.Chinese();
                var viewModel = new StartupViewModel(
                    protection, localizer, new FakeDialogService(), new FakeUiThread(), _ => Task.FromResult<string?>(null));
                var window = new StartupWindow { DataContext = viewModel };
                LocalizationManager.Instance.SetPreference(language);
                await viewModel.RunCommand.ExecuteAsync(null);

                Render(window, $"startup-key-lost-{language}", language);

                var visible = window.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.IsEffectivelyVisible && b.Name != "TitleCloseButton").Select(b => b.Content as string).ToList();
                visible.Should().HaveCount(3).And.Contain(reset);
                window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).Should().Contain(viewModel.Message);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the splash screen shows the application name, version and current step, and closes from code.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="step">The expected step text.</param>
    [Theory]
    [InlineData("en", "Opening account databases (2 of 4)…")]
    [InlineData("zh-Hans", "正在打开账户数据库（2/4）…")]
    public async Task SplashWindow_StepReported_ShowsVersionAndStep(string language, string step)
    {
        await DispatchAsync(
            () =>
            {
                var localizer = language == "en" ? TestLocalizer.English() : TestLocalizer.Chinese();
                var viewModel = new SplashViewModel(localizer, new FakeUiThread());
                var window = new SplashWindow { DataContext = viewModel };
                LocalizationManager.Instance.SetPreference(language);
                viewModel.Report(new Swiftlet.Desktop.Hosting.StartupProgress(Swiftlet.Desktop.Hosting.StartupStage.OpeningAccount, 2, 4));

                Render(window, $"splash-{language}", language);

                window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)
                    .Should().Contain("Swiftlet").And.Contain(viewModel.Version).And.Contain(step);
                var closed = false;
                window.Closed += (_, _) => closed = true;
                window.Close();
                closed.Should().BeTrue();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the reading pane shows its placeholder when nothing is selected.
    /// </summary>
    [Fact]
    public async Task MainWindow_NothingSelected_ShowsPlaceholder()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                await scenario.StartAsync();

                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-empty");

                window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).Should().Contain("选择一封邮件阅读");
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the add-account dialog reveals the server settings for an unknown provider.
    /// </summary>
    [Fact]
    public async Task AddAccountWindow_UnknownProvider_ShowsServerSettings()
    {
        await Session.Dispatch(
            () =>
            {
                var viewModel = new AddAccountViewModel(new FakeDispatcher(), TestLocalizer.Chinese()) { Email = "me@corp.example", Password = "secret" };
                var window = new AddAccountWindow { DataContext = viewModel };
                Render(window, "add-account");

                var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                texts.Should().Contain("IMAP").And.Contain("SMTP");
                texts.Should().Contain(t => t != null && t.Contains("未识别", StringComparison.Ordinal));
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies both account dialogs offer every color inside the window, mark the current one and take a click, in both
    /// themes.
    /// </summary>
    /// <param name="edit">Whether the account settings dialog is shown, otherwise the add-account dialog.</param>
    /// <param name="dark">Whether the dark theme is used.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AccountDialogs_ColorSwatches_SelectByClick(bool edit, bool dark)
    {
        await DispatchAsync(
            async () =>
            {
                var palette = Swiftlet.Domain.Accounts.AccountColors.Palette;
                var application = Avalonia.Application.Current!;
                application.RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
                try
                {
                    LocalizationManager.Instance.SetPreference("zh-Hans");
                    Window window;
                    Func<string?> selected;
                    if (edit)
                    {
                        var viewModel = new EditAccountViewModel(new FakeDispatcher(), new FakeDialogService(), TestLocalizer.Chinese());
                        viewModel.Load(TestData.Account(), []);
                        window = new EditAccountWindow { DataContext = viewModel };
                        selected = () => viewModel.Color;
                    }
                    else
                    {
                        var viewModel = new AddAccountViewModel(new FakeDispatcher(), TestLocalizer.Chinese());
                        await viewModel.LoadAsync();
                        viewModel.Color = palette[0];
                        window = new AddAccountWindow { DataContext = viewModel };
                        selected = () => viewModel.Color;
                    }

                    Render(window, $"account-colors-{(edit ? "edit" : "add")}-{(dark ? "dark" : "light")}");

                    var swatches = window.FindControl<ListBox>("ColorSwatches")!;
                    var items = swatches.GetVisualDescendants().OfType<ListBoxItem>().ToList();
                    items.Should().HaveCount(palette.Count);
                    items.Single(i => i.IsSelected).DataContext.Should().Be(selected());
                    foreach (var item in items)
                    {
                        item.Bounds.Width.Should().BeGreaterThan(0);
                        item.TranslatePoint(new Point(item.Bounds.Width, 0), window)!.Value.X.Should().BeLessThanOrEqualTo(window.ClientSize.Width);
                        Avalonia.Automation.AutomationProperties.GetName(item).Should().Be((string)item.DataContext!);
                    }

                    var target = items[^1];
                    var center = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
                    window.MouseDown(center, MouseButton.Left);
                    window.MouseUp(center, MouseButton.Left);
                    Dispatcher.UIThread.RunJobs();

                    selected().Should().Be(palette[^1]);
                    window.Close();
                }
                finally
                {
                    application.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
                }
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the add-account dialog links an address to its provider's app password page, without an underline.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="provider">The mail domain without its suffix.</param>
    /// <param name="caption">The expected link text.</param>
    /// <param name="page">The expected page.</param>
    [Theory]
    [InlineData("en", "gmail", "Create a Gmail app password (requires 2-Step Verification)", "https://myaccount.google.com/apppasswords")]
    [InlineData("zh-Hans", "gmail", "生成 Gmail 应用专用密码（需先开启两步验证）", "https://myaccount.google.com/apppasswords")]
    [InlineData("en", "icloud", "Create an iCloud app-specific password (requires two-factor authentication)", "https://account.apple.com/")]
    [InlineData("zh-Hans", "icloud", "生成 iCloud App 专用密码（需先开启双重认证）", "https://account.apple.com/")]
    public async Task AddAccountWindow_AppPasswordProvider_ShowsLink(string language, string provider, string caption, string page)
    {
        await Session.Dispatch(
            () =>
            {
                var localizer = language == "en" ? TestLocalizer.English() : TestLocalizer.Chinese();
                var viewModel = new AddAccountViewModel(new FakeDispatcher(), localizer) { Email = $"me@{provider}.com" };
                var window = new AddAccountWindow { DataContext = viewModel };
                Render(window, $"add-account-{provider}-{language}", language);

                var link = window.GetVisualDescendants().OfType<HyperlinkButton>().Single();
                link.IsVisible.Should().BeTrue();
                link.Content.Should().Be(caption);
                link.NavigateUri.Should().Be(new Uri(page));
                link.GetVisualDescendants().OfType<TextBlock>().Single().TextDecorations.Should().BeNullOrEmpty();

                viewModel.Email = "me@qq.com";
                Dispatcher.UIThread.RunJobs();
                link.IsVisible.Should().BeFalse();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("en", false, "Save")]
    [InlineData("zh-Hans", false, "保存")]
    [InlineData("en", true, "Save")]
    [InlineData("zh-Hans", true, "保存")]
    public async Task EditAccountWindow_ShowsServerSettingsOnlyForPasswordAccounts(string language, bool oauth, string save)
    {
        await Session.Dispatch(
            () =>
            {
                var localizer = language == "en" ? TestLocalizer.English() : TestLocalizer.Chinese();
                LocalizationManager.Instance.SetPreference(language);
                var viewModel = new EditAccountViewModel(new FakeDispatcher(), new FakeDialogService(), localizer);
                var account = oauth ? TestData.OAuthAccount() : TestData.Account();
                viewModel.Load(account, [TestData.Folder(account, "Archive", Swiftlet.Domain.Folders.FolderRole.Archive)]);
                var window = new EditAccountWindow { DataContext = viewModel };
                Render(window, $"edit-account-{(oauth ? "oauth" : "password")}-{language}", language);

                var visible = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
                visible.Should().Contain(viewModel.Email);
                visible.Contains("IMAP").Should().Be(!oauth);
                window.GetVisualDescendants().OfType<TextBox>().Count(t => t.IsEffectivelyVisible).Should().Be(oauth ? 2 : 7);
                window.GetVisualDescendants().OfType<Button>().Select(b => b.Content as string).Should().Contain(save);
                window.GetVisualDescendants().OfType<ComboBox>().Select(c => c.SelectedItem).Should()
                    .Contain(viewModel.ArchiveFolderOptions[0]);
                visible.Should().Contain(localizer["EditAccount_ArchiveFolder"]);
                visible.Should().Contain(localizer["EditAccount_Signature"]).And.Contain(localizer["EditAccount_SignatureHint"]);
                visible.Should().Contain(localizer["EditAccount_TrashRetention"]);
                visible.Should().Contain(viewModel.TrashRetentionHint);
                visible.Should().Contain(localizer["EditAccount_JunkRetention"]);
                visible.Should().Contain(viewModel.JunkRetentionHint);
                visible.Should().Contain(localizer["EditAccount_GroupGeneral"])
                    .And.Contain(localizer["EditAccount_GroupSync"])
                    .And.Contain(localizer["EditAccount_GroupConnection"]);
                visible.Contains(localizer["EditAccount_Password"]).Should().Be(!oauth);
                visible.Contains(localizer["EditAccount_OAuthHint"]).Should().Be(oauth);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the compose window renders a reply with its fields filled.
    /// </summary>
    [Fact]
    public async Task ComposeWindow_Reply_ShowsPrefilledFields()
    {
        await Session.Dispatch(
            () =>
            {
                var account = TestData.Account();
                var request = new ComposeRequest(ComposeMode.Reply, account.Id, "alice@example.com", "Re: Hello", "\n\n> quoted", "<1@x.com>");
                var viewModel = new ComposeViewModel(new FakeDispatcher(), new FakeDialogService(), TestLocalizer.Chinese(), [account], request);
                var window = new ComposeWindow { DataContext = viewModel };
                Render(window, "compose");

                var boxes = window.GetVisualDescendants().OfType<TextBox>().Select(t => t.Text).ToList();
                boxes.Should().Contain("alice@example.com").And.Contain("Re: Hello");
                window.Title.Should().Be("回复");
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies a file dropped over the message text box becomes an attachment.
    /// </summary>
    [Fact]
    public async Task ComposeWindow_FileDroppedOverBody_AddsAttachment()
    {
        var path = Path.Combine(Path.GetTempPath(), $"swiftlet-drop-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(path, "hello", TestContext.Current.CancellationToken);
        try
        {
            await Session.Dispatch(
                async () =>
                {
                    var account = TestData.Account();
                    var request = new ComposeRequest(ComposeMode.New, account.Id, string.Empty, string.Empty, string.Empty, null);
                    var viewModel = new ComposeViewModel(new FakeDispatcher(), new FakeDialogService(), TestLocalizer.English(), [account], request);
                    var window = new ComposeWindow { DataContext = viewModel };
                    Render(window, "compose-drop", "en");
                    var body = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "BodyBox");
                    var file = await window.StorageProvider.TryGetFileFromPathAsync(new Uri(path));
                    file.Should().NotBeNull();
                    var data = new Avalonia.Input.DataTransfer();
                    data.Add(Avalonia.Input.DataTransferItem.CreateFile(file!));
                    var point = body.TranslatePoint(new Point(20, 20), window)!.Value;
                    var before = window.FindControl<Border>("Card")!.BorderBrush;

                    window.DragDrop(point, Avalonia.Input.Raw.RawDragEventType.DragEnter, data, Avalonia.Input.DragDropEffects.Copy, RawInputModifiers.None);
                    window.DragDrop(point, Avalonia.Input.Raw.RawDragEventType.DragOver, data, Avalonia.Input.DragDropEffects.Copy, RawInputModifiers.None);
                    var card = window.FindControl<Border>("Card")!;
                    card.Classes.Should().Contain("dropTarget", "the card is outlined while files are over it");
                    card.BorderBrush.Should().NotBeSameAs(before);
                    window.DragDrop(point, Avalonia.Input.Raw.RawDragEventType.Drop, data, Avalonia.Input.DragDropEffects.Copy, RawInputModifiers.None);

                    viewModel.Attachments.Should().ContainSingle().Which.Path.Should().Be(path);
                    window.Close();
                },
                TestContext.Current.CancellationToken);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Verifies the compose window starts as plain text with the formatting buttons off, and that choosing HTML turns them
    /// on and shows the rich text editor instead of the text box.
    /// </summary>
    [Fact]
    public async Task ComposeWindow_HtmlRadio_EnablesToolbarAndShowsEditor()
    {
        await Session.Dispatch(
            () =>
            {
                var account = TestData.Account();
                var request = new ComposeRequest(ComposeMode.New, account.Id, string.Empty, string.Empty, "hello", null);
                var viewModel = new ComposeViewModel(new FakeDispatcher(), new FakeDialogService(), TestLocalizer.Chinese(), [account], request);
                var window = new ComposeWindow { DataContext = viewModel };
                Render(window, "compose-html");

                var radios = window.GetVisualDescendants().OfType<RadioButton>().ToList();
                var bold = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "BoldButton");
                var body = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "BodyBox");
                var editor = window.GetVisualDescendants().OfType<HtmlEditorView>().Single();
                radios.Select(r => r.IsChecked).Should().Equal(true, false);
                bold.IsEnabled.Should().BeFalse();
                body.IsVisible.Should().BeTrue();
                editor.IsVisible.Should().BeFalse();

                radios[1].IsChecked = true;

                viewModel.FormatAsHtml.Should().BeTrue();
                radios[0].IsChecked.Should().BeFalse();
                bold.IsEnabled.Should().BeTrue();
                body.IsVisible.Should().BeFalse();
                editor.IsVisible.Should().BeTrue();
                editor.Request!.Html.Should().Be("hello");

                editor.IsDark.Should().BeFalse();
                window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
                editor.IsDark.Should().BeTrue();
                window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
                editor.IsDark.Should().BeFalse();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the Cc and Bcc fields appear only on request, and the focus then moves to Cc.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="caption">The expected caption of the button that shows the fields.</param>
    [Theory]
    [InlineData("zh-Hans", "抄送/密送")]
    [InlineData("en", "Cc/Bcc")]
    public async Task ComposeWindow_ShowCcBcc_RevealsTheFieldsAndFocusesCc(string language, string caption)
    {
        await DispatchAsync(
            () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var account = TestData.Account();
                var viewModel = new ComposeViewModel(
                    new FakeDispatcher(),
                    new FakeDialogService(),
                    language == "en" ? TestLocalizer.English() : TestLocalizer.Chinese(),
                    [account],
                    new ComposeRequest(ComposeMode.New, account.Id, string.Empty, string.Empty, string.Empty, null));
                var window = new ComposeWindow { DataContext = viewModel };
                Render(window, $"compose-cc-hidden-{language}", language);
                var boxes = window.GetVisualDescendants().OfType<RecipientBox>().ToList();
                var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == caption);

                boxes.Select(b => b.IsEffectivelyVisible).Should().Equal(true, false, false);
                button.IsEffectivelyVisible.Should().BeTrue();

                button.Command!.Execute(null);
                Dispatcher.UIThread.RunJobs();

                Snapshot(window, $"compose-cc-shown-{language}");
                boxes.Select(b => b.IsEffectivelyVisible).Should().Equal(true, true, true);
                button.IsEffectivelyVisible.Should().BeFalse();
                boxes[1].IsKeyboardFocusWithin.Should().BeTrue();
                window.Close();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the tree shows the unified inbox, accounts and labels, and the toolbar has a delete button, in both languages.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="unifiedInbox">The expected unified inbox caption.</param>
    /// <param name="delete">The expected delete button caption.</param>
    [Theory]
    [InlineData("zh-Hans", "统一收件箱", "删除")]
    [InlineData("en", "Unified Inbox", "Delete")]
    public async Task MainWindow_WithUnifiedInboxAndLabels_Renders(string language, string unifiedInbox, string delete)
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference(language);
                scenario.Messages[0].AddLabel(scenario.Work);
                await scenario.StartAsync();
                scenario.ViewModel.SelectedNode = scenario.ViewModel.TreeRoots[0];
                await scenario.ViewModel.WhenIdleAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();

                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, $"main-window-labels-{language}", language);
                UiQueries.ExpandReaderActions(window);

                window.GetVisualDescendants().OfType<TreeView>().Single().ItemCount.Should().Be(3);
                var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                texts.Should().Contain(unifiedInbox).And.Contain("Work");
                UiQueries.ButtonCaptions(window).Should().Contain(delete);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies a message with remote images shows the privacy banner with a working load button, in both languages.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="notice">The expected banner text.</param>
    /// <param name="loadButton">The expected button caption.</param>
    [Theory]
    [InlineData("zh-Hans", "为保护隐私，已阻止加载远程图片。", "加载图片")]
    [InlineData("en", "Remote images were blocked to protect your privacy.", "Load images")]
    public async Task MainWindow_RemoteImagesBlocked_ShowsBannerUntilLoaded(string language, string notice, string loadButton)
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference(language);
                scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<img src=\"https://x.example/a.png\">");
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();

                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, $"main-window-remote-images-{language}", language);

                var banner = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == notice);
                banner.IsEffectivelyVisible.Should().BeTrue();
                var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == loadButton);
                button.Command!.Execute(null);
                Render(window, $"main-window-remote-images-loaded-{language}", language);

                banner.IsEffectivelyVisible.Should().BeFalse();
                scenario.ViewModel.SelectedMessage!.AllowRemoteImages.Should().BeTrue();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the banner's load button is a split button whose drop-down offers the two "always allow" choices, in both languages.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="loadButton">The expected caption of the main button.</param>
    /// <param name="senderText">The expected text of the "always allow this sender" choice.</param>
    /// <param name="domainText">The expected text of the "always allow this domain" choice.</param>
    [Theory]
    [InlineData("zh-Hans", "加载图片", "总是加载 alice@example.com 的图片", "总是加载 example.com 域发件人的图片")]
    [InlineData("en", "Load images", "Always load images from alice@example.com", "Always load images from senders at example.com")]
    public async Task MainWindow_RemoteImagesBlocked_SplitButtonOffersAlwaysAllowChoices(
        string language,
        string loadButton,
        string senderText,
        string domainText)
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference(language);
                scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<img src=\"https://x.example/a.png\">");
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();

                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, $"main-window-split-button-{language}", language);

                var split = window.GetVisualDescendants().OfType<SplitButton>().Single();
                split.IsEffectivelyVisible.Should().BeTrue();
                split.Content.Should().Be(loadButton);
                var menu = split.Flyout.Should().BeOfType<MenuFlyout>().Subject;
                menu.Items.OfType<MenuItem>().Should().HaveCount(2);
                var selected = scenario.ViewModel.SelectedMessage!;
                selected.AlwaysAllowSenderText.Should().Be(senderText);
                selected.AlwaysAllowDomainText.Should().Be(domainText);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the settings window lists the saved remote image rules with their kind, removes them by button and
    /// Delete key and adds one with Enter, in both languages.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="heading">The expected section heading.</param>
    /// <param name="address">The expected mark of an address rule.</param>
    /// <param name="domain">The expected mark of a domain rule.</param>
    /// <param name="add">The expected caption of the add button.</param>
    /// <param name="remove">The expected name of the remove buttons.</param>
    [Theory]
    [InlineData("zh-Hans", "远程图片", "地址", "域名", "添加", "删除")]
    [InlineData("en", "Remote images", "Address", "Domain", "Add", "Remove")]
    public async Task SettingsWindow_RemoteImageRules_ShowsRowsAndRemovesThem(
        string language,
        string heading,
        string address,
        string domain,
        string add,
        string remove)
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var rules = new FakeRemoteImageRules();
                foreach (var rule in (string[])["shop.com", "news@other.org", "promo.example.net"])
                {
                    await rules.AddAsync(rule, TestContext.Current.CancellationToken);
                }

                var viewModel = new SettingsViewModel(new FakeAppSettings(), LocalizationManager.Instance, rules);
                var window = new SettingsWindow { DataContext = viewModel };
                Render(window, $"settings-remote-images-{language}", language);
                SelectSettingsPage(window, 4, $"settings-remote-images-{language}");

                var list = window.GetVisualDescendants().OfType<ListBox>().Single();
                list.ItemCount.Should().Be(3);
                var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible)
                    .Select(t => t.Text).ToList();
                texts.Should().Contain([heading, "shop.com", address, domain]);
                var buttons = window.GetVisualDescendants().OfType<Button>().ToList();
                buttons.Select(b => b.Content as string).Should().Contain(add);
                var removeButtons = buttons.Where(b => AutomationProperties.GetName(b) == remove).ToList();
                removeButtons.Should().HaveCount(3);

                removeButtons[0].Command!.Execute(removeButtons[0].CommandParameter);
                Dispatcher.UIThread.RunJobs();

                rules.RemoveCalls.Should().Equal("news@other.org");
                list.ItemCount.Should().Be(2);

                list.SelectedIndex = 0;
                list.ContainerFromIndex(0)!.Focus();
                window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();

                rules.RemoveCalls.Should().Equal("news@other.org", "promo.example.net");

                var input = window.GetVisualDescendants().OfType<TextBox>()
                    .Single(t => t.IsEffectivelyVisible && t.Text is not { Length: > 0 } && t.InnerLeftContent is null);
                input.Focus();
                viewModel.NewRemoteImageRule = "new.example.com";
                Dispatcher.UIThread.RunJobs();
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();

                rules.Rules.Should().Contain("new.example.com");
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the privacy page says that nothing is saved instead of showing an empty list.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="empty">The expected empty text.</param>
    [Theory]
    [InlineData("zh-Hans", "还没有允许的发件人。")]
    [InlineData("en", "No senders are allowed yet.")]
    public async Task SettingsWindow_NoRemoteImageRules_ShowsEmptyState(string language, string empty)
    {
        await DispatchAsync(
            () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var viewModel = new SettingsViewModel(
                    new FakeAppSettings(), LocalizationManager.Instance, new FakeRemoteImageRules());
                var window = new SettingsWindow { DataContext = viewModel };
                Render(window, $"settings-remote-images-empty-{language}", language);
                SelectSettingsPage(window, 4, $"settings-remote-images-empty-{language}");

                window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible)
                    .Select(t => t.Text).Should().Contain(empty);
                window.GetVisualDescendants().OfType<ListBox>().Should().OnlyContain(l => !l.IsEffectivelyVisible);
                window.GetVisualDescendants().OfType<TextBox>().Count(t => t.IsEffectivelyVisible).Should().Be(1);
                window.Close();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the label manager shows the labels as a tree with an edit and a delete button per row and no input
    /// boxes in the rows, in both languages.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="title">The expected window title.</param>
    /// <param name="add">The expected add button caption.</param>
    [Theory]
    [InlineData("zh-Hans", "管理标签", "添加")]
    [InlineData("en", "Manage labels", "Add")]
    public async Task LabelManagerWindow_Renders(string language, string title, string add)
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var dispatcher = new FakeDispatcher();
                dispatcher.On<Swiftlet.Application.Labels.GetLabelsQuery>(_ => (IReadOnlyList<Swiftlet.Domain.Labels.Label>)new List<Swiftlet.Domain.Labels.Label>
                {
                    Swiftlet.Domain.Labels.Label.Create("Travel", "#1E88E5"),
                    Swiftlet.Domain.Labels.Label.Create("Work/A", "#E53935"),
                    Swiftlet.Domain.Labels.Label.Create("Work/B", "#43A047"),
                });
                var viewModel = new LabelManagerViewModel(dispatcher, new FakeDialogService(), LocalizationManager.Instance) { NewName = "Receipts" };
                await viewModel.InitializeAsync();
                viewModel.ErrorText = LocalizationManager.Instance["Labels_ErrorInvalid"];
                var window = new LabelManagerWindow { DataContext = viewModel };
                Render(window, $"label-manager-{language}", language);

                window.Title.Should().Be(title);
                var buttons = window.GetVisualDescendants().OfType<Button>().ToList();
                buttons.Select(b => b.Content as string).Should().Contain(add);
                window.GetVisualDescendants().OfType<TextBox>().Select(t => t.Text).Should().Equal(["Receipts"]);
                window.GetVisualDescendants().OfType<ComboBox>().Should().BeEmpty();
                var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
                texts.Should().Contain(["Travel", "Work", "A", "B"]);
                buttons.Where(b => b.Command == viewModel.DeleteCommand).Should().HaveCount(3)
                    .And.OnlyContain(b => b.Content is PathIcon && b.Classes.Contains("danger") && ToolTip.GetTip(b) != null);
                buttons.Count(b => b.Command == viewModel.EditCommand).Should().Be(3);
                var addButton = buttons.Single(b => b.Command == viewModel.AddCommand);
                var nameBox = window.GetVisualDescendants().OfType<TextBox>().Single();
                addButton.Bounds.Height.Should().BeApproximately(nameBox.Bounds.Height, 0.5);
                addButton.Bounds.Width.Should().BeGreaterThanOrEqualTo(72);
                var close = buttons.Single(b => b.Command == viewModel.CloseCommand);
                close.MinWidth.Should().Be(88);
                close.Bounds.Width.Should().BeGreaterThanOrEqualTo(88);
                close.TranslatePoint(default, window)!.Value.X.Should().BeGreaterThan(window.Bounds.Width / 2);
                buttons.Count(b => b.Command == viewModel.RenameGroupCommand).Should().Be(1);
                buttons.Count(b => b.Command == viewModel.DeleteGroupCommand).Should().Be(1);
                window.GetVisualDescendants().OfType<ListBox>().Single().Classes.Should().Contain("swatches");
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the label manager explains an empty list.
    /// </summary>
    [Fact]
    public async Task LabelManagerWindow_NoLabels_ShowsHint()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var dispatcher = new FakeDispatcher();
                dispatcher.On<Swiftlet.Application.Labels.GetLabelsQuery>(_ => (IReadOnlyList<Swiftlet.Domain.Labels.Label>)new List<Swiftlet.Domain.Labels.Label>());
                var viewModel = new LabelManagerViewModel(dispatcher, new FakeDialogService(), LocalizationManager.Instance);
                await viewModel.InitializeAsync();
                var window = new LabelManagerWindow { DataContext = viewModel };
                Render(window, "label-manager-empty", "en");

                window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text)
                    .Should().Contain(LocalizationManager.Instance["Labels_Empty"]);
                window.GetVisualDescendants().OfType<TreeView>().Single().IsEffectivelyVisible.Should().BeFalse();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the contacts window shows the card of a contact, the form editing it, and the collected addresses with
    /// the actions for one and for several of them, in both languages.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="title">The expected window title.</param>
    /// <param name="add">The expected caption of the button adding collected addresses.</param>
    [Theory]
    [InlineData("zh-Hans", "通讯录", "加入联系人")]
    [InlineData("en", "Contacts", "Add to contacts")]
    public async Task ContactsWindow_Renders(string language, string title, string add)
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var viewModel = await CreateContactsAsync(LocalizationManager.Instance);
                var window = new ContactsWindow { DataContext = viewModel };
                Render(window, $"contacts-{language}", language);
                viewModel.SelectedContact = viewModel.Contacts.Single(c => c.Contact.Emails.Count == 2);
                Snapshot(window, $"contacts-card-{language}");

                window.Title.Should().Be(title);
                List<Button> Visible() => window.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.IsEffectivelyVisible).ToList();
                Visible().Where(b => b.Command == viewModel.CopyCommand).Should().HaveCount(3)
                    .And.OnlyContain(b => ToolTip.GetTip(b) != null);
                Visible().Where(b => b.Command == viewModel.WriteCommand && b.Content is PathIcon).Should().HaveCount(2);
                window.GetVisualDescendants().OfType<TextBox>().Where(t => t.IsEffectivelyVisible)
                    .Should().ContainSingle("only the search box can be typed in while viewing");

                viewModel.EditCommand.Execute(null);
                Snapshot(window, $"contacts-edit-{language}");

                var boxes = window.GetVisualDescendants().OfType<TextBox>().Where(t => t.IsEffectivelyVisible).ToList();
                boxes.Select(t => t.Text).Should().Contain(["张", "三", "zhang@example.com", "zhangsan@work.example.com"]);
                var familyName = boxes.Single(t => t.Text == "张").TranslatePoint(default, window)!.Value.X;
                var givenName = boxes.Single(t => t.Text == "三").TranslatePoint(default, window)!.Value.X;
                (familyName < givenName).Should().Be(language == "zh-Hans", "Chinese names put the family name first");
                Visible().Where(b => viewModel.Emails.Any(f => f.RemoveCommand == b.Command)).Should().HaveCount(2)
                    .And.OnlyContain(b => ToolTip.GetTip(b) != null);
                Visible().Where(b => viewModel.Emails.Any(f => f.MakePrimaryCommand == b.Command)).Should().HaveCount(2)
                    .And.OnlyContain(b => ToolTip.GetTip(b) != null);
                Visible().Should().Contain(b => b.Command == viewModel.SaveCommand)
                    .And.Contain(b => b.Command == viewModel.CancelCommand);

                await viewModel.CancelCommand.ExecuteAsync(null);
                viewModel.SelectedPage = 1;
                Snapshot(window, $"contacts-collected-empty-selection-{language}");
                var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.IsEffectivelyVisible);
                list.SelectedIndex = 0;
                Snapshot(window, $"contacts-collected-one-{language}");

                viewModel.SelectedCollected.Should().ContainSingle();
                Visible().Should().ContainSingle(b => b.Command == viewModel.WriteCollectedCommand);

                list.SelectAll();
                Snapshot(window, $"contacts-collected-many-{language}");

                viewModel.SelectedCollected.Should().HaveCount(2);
                Visible().Should().ContainSingle(b => b.Command == viewModel.AddSelectedCollectedCommand)
                    .Which.Content.Should().Be(add);
                Visible().Should().NotContain(b => b.Command == viewModel.WriteCollectedCommand);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies typing a recipient opens the suggestions, and choosing one with the keyboard completes the entry.
    /// </summary>
    [Fact]
    public async Task ComposeWindow_TypingRecipient_SuggestsAndCompletes()
    {
        await DispatchAsync(
            () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var account = TestData.Account();
                var viewModel = new ComposeViewModel(
                    new FakeDispatcher(),
                    new FakeDialogService(),
                    TestLocalizer.English(),
                    [account],
                    new ComposeRequest(ComposeMode.New, account.Id, string.Empty, string.Empty, string.Empty, null))
                {
                    Suggestions = [new("Alice", "alice@example.com"), new("Bob", "bob@example.com")],
                };
                var window = new ComposeWindow { DataContext = viewModel };
                Render(window, "compose-suggestions-closed", "en");
                var box = window.GetVisualDescendants().OfType<RecipientBox>().First();
                var input = box.GetVisualDescendants().OfType<TextBox>().Single();
                input.Focus();
                Dispatcher.UIThread.RunJobs();

                window.KeyTextInput("carol@example.com, ali");
                Dispatcher.UIThread.RunJobs();

                box.IsDropDownOpen.Should().BeTrue();
                Snapshot(window, "compose-suggestions-open");

                window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();

                viewModel.To.Should().Be("carol@example.com, Alice <alice@example.com>, ");
                input.CaretIndex.Should().Be(viewModel.To.Length);
                box.IsDropDownOpen.Should().BeFalse();

                window.KeyTextInput("bo");
                Dispatcher.UIThread.RunJobs();

                viewModel.To.Should().Be("carol@example.com, Alice <alice@example.com>, bo");
                box.IsDropDownOpen.Should().BeTrue();
                window.Close();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the settings window shows the pickers, the checkboxes, their hints and the close button on their pages, in
    /// both languages.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="title">The expected window title.</param>
    /// <param name="checkbox">The expected checkbox caption.</param>
    /// <param name="close">The expected close button caption.</param>
    [Theory]
    [InlineData("zh-Hans", "设置", "删除服务器上已删除的邮件的本地副本", "关闭")]
    [InlineData("en", "Settings", "Remove local messages that were deleted on the server", "Close")]
    public async Task SettingsWindow_Renders(string language, string title, string checkbox, string close)
    {
        await Session.Dispatch(
            () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var selector = new LanguageSelectorViewModel(
                    LocalizationManager.Instance,
                    new FakeLanguageStore(),
                    Microsoft.Extensions.Logging.Abstractions.NullLogger<LanguageSelectorViewModel>.Instance);
                var viewModel = new SettingsViewModel(
                    new FakeAppSettings(),
                    LocalizationManager.Instance,
                    new FakeRemoteImageRules(),
                    languageSelector: selector,
                    autoStart: new FakeAutoStart());
                var window = new SettingsWindow { DataContext = viewModel };
                Render(window, $"settings-general-{language}", language);

                if (!OperatingSystem.IsMacOS())
                {
                    // On macOS the title names the shown pane instead (see SettingsWindow_OnMacOS_NamesPaneAndRemembersIt).
                    window.Title.Should().Be(title);
                }
                List<object?> Choices() => window.GetVisualDescendants().OfType<ComboBox>().Where(c => c.IsEffectivelyVisible)
                    .Select(c => c.SelectedItem).ToList();
                List<CheckBox> Boxes() => window.GetVisualDescendants().OfType<CheckBox>().ToList();
                void AssertChoicesNamed() => window.GetVisualDescendants().OfType<ComboBox>().Where(c => c.IsEffectivelyVisible)
                    .Should().OnlyContain(c => !string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(c)));

                Choices().Should().Equal(selector.SelectedOption, viewModel.SelectedContactNameOrder, viewModel.SelectedLogLevel);
                AssertChoicesNamed();
                Boxes().Should().ContainSingle().Which.IsChecked.Should().BeTrue("the delete confirmation is on by default");
                window.GetVisualDescendants().OfType<Button>().Select(b => b.Content as string).Should().Contain(close);

                SelectSettingsPage(window, 1, $"settings-appearance-{language}");

                Choices().Should().Equal(viewModel.SelectedTheme, viewModel.SelectedColorScheme);
                AssertChoicesNamed();
                Boxes().Should().ContainSingle().Which.IsChecked.Should().BeTrue("mail follows the theme by default");

                SelectSettingsPage(window, 2, $"settings-startup-{language}");

                Choices().Should().Equal(viewModel.SelectedTrayUnreadStyle);
                AssertChoicesNamed();
                var startupBoxes = Boxes();
                startupBoxes.Should().HaveCount(4);
                startupBoxes.Take(2).Should().OnlyContain(
                    b => b.IsChecked == false && b.IsEffectivelyVisible,
                    "the start at sign-in and the hidden start are off by default");
                startupBoxes.Skip(2).Should().OnlyContain(b => b.IsChecked == true, "the tray and notification settings are on by default");

                SelectSettingsPage(window, 5, $"settings-performance-{language}");

                var performanceBoxes = window.GetVisualDescendants().OfType<CheckBox>().ToList();
                performanceBoxes.Select(b => b.IsChecked).Should().Equal(
                    [false, false, false],
                    "neither memory saving option is on by default and the animations are not turned off");

                SelectSettingsPage(window, 3, $"settings-sync-{language}");

                var boxes = window.GetVisualDescendants().OfType<CheckBox>().ToList();
                boxes.Should().HaveCount(2);
                var box = boxes.Single(b => b.Content as string == checkbox);
                box.IsChecked.Should().BeFalse();
                boxes.Where(b => b != box).Should().OnlyContain(b => b.IsChecked == true, "the history download is on by default");
                window.GetVisualDescendants().OfType<TextBlock>().Count(t => !string.IsNullOrEmpty(t.Text) && t.Text.Length > 40).Should().BeGreaterThan(0);
                window.Close();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the sidebar names every page and the "About" page shows the version, the links and the folder buttons,
    /// also at the smallest window size.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="pages">The expected names of the pages, separated by '|'.</param>
    /// <param name="openLogs">The expected caption of the log folder button.</param>
    [Theory]
    [InlineData("zh-Hans", "通用|外观|启动与通知|同步|隐私与安全|性能|AI|关于", "打开日志目录")]
    [InlineData("en", "General|Appearance|Startup & alerts|Sync|Privacy & security|Performance|AI|About", "Open log folder")]
    public async Task SettingsWindow_AboutPage_ShowsVersionLinksAndFolders(string language, string pages, string openLogs)
    {
        await Session.Dispatch(
            () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var about = new AboutViewModel(
                    new FakeDialogService(), LocalizationManager.Instance, new Swiftlet.Desktop.Hosting.AppPaths("data"));
                var viewModel = new SettingsViewModel(
                    new FakeAppSettings(),
                    LocalizationManager.Instance,
                    new FakeRemoteImageRules(),
                    about: about,
                    ai: CreateAiPage());
                var window = new SettingsWindow { DataContext = viewModel };
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                Render(window, $"settings-minimum-{language}", language);

                var items = window.GetVisualDescendants().OfType<TabItem>().ToList();
                items.Select(Avalonia.Automation.AutomationProperties.GetName).Should().Equal(pages.Split('|'));
                items.Should().OnlyContain(i => i.IsEffectivelyVisible && i.Bounds.Width > 0);

                SelectSettingsPage(window, 6, $"settings-ai-{language}");

                window.GetVisualDescendants().OfType<ComboBox>().Where(c => c.IsEffectivelyVisible)
                    .Should().HaveCount(4, "one per AI feature");

                SelectSettingsPage(window, 7, $"settings-about-{language}");

                window.GetVisualDescendants().OfType<SelectableTextBlock>().Select(t => t.Text).Should().Contain(about.VersionText);
                window.GetVisualDescendants().OfType<HyperlinkButton>().Select(l => l.NavigateUri).Should().Equal(
                    about.HomePage, about.IssuesPage, about.LicensePage, about.ThirdPartyNoticesPage, about.PrivacyPage, about.TermsPage);
                window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == openLogs)
                    .Command.Should().BeSameAs(about.OpenLogFolderCommand);
                window.Close();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the "About" page offers the newer version that was found.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="show">The expected caption of the button opening the update window.</param>
    [Theory]
    [InlineData("zh-Hans", "查看新版本")]
    [InlineData("en", "View new version")]
    public async Task SettingsWindow_AboutPageWithUpdate_ShowsUpdateButtons(string language, string show)
    {
        await Session.Dispatch(
            () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var settings = new FakeAppSettings();
                var updates = new FakeUpdateService { Status = UpdateStatus.Available, Available = FakeUpdateService.Newer };
                var about = new AboutViewModel(
                    new FakeDialogService(), LocalizationManager.Instance, new Swiftlet.Desktop.Hosting.AppPaths("data"),
                    updates: updates, settings: settings);
                var viewModel = new SettingsViewModel(
                    settings, LocalizationManager.Instance, new FakeRemoteImageRules(), about: about);
                var window = new SettingsWindow { DataContext = viewModel };
                Render(window, $"settings-update-window-{language}", language);

                SelectSettingsPage(window, 7, $"settings-about-update-{language}");

                window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == show)
                    .IsEffectivelyVisible.Should().BeTrue();
                window.Close();
                viewModel.Detach();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the update window shows the buttons that belong to each step.
    /// </summary>
    /// <param name="language">The UI language.</param>
    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("en")]
    public async Task UpdateWindow_EachStep_ShowsItsButtons(string language)
    {
        await Session.Dispatch(
            () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var updates = new FakeUpdateService { Available = FakeUpdateService.Newer, CanInstall = true };
                var viewModel = new UpdateViewModel(updates, FakeUpdateService.Newer, "1.0.0", LocalizationManager.Instance);
                var window = new UpdateWindow { DataContext = viewModel };
                Render(window, $"update-prompt-{language}", language);

                bool Visible(string name) => window.FindControl<Button>(name)!.IsEffectivelyVisible;
                string[] names = ["SkipButton", "LaterButton", "CancelDownloadButton", "UpdateButton"];
                names.Select(Visible).Should().Equal(true, true, false, true);

                viewModel.Step = UpdateStep.Downloading;
                viewModel.ProgressText = "1 MB";
                viewModel.ProgressValue = 40;
                Snapshot(window, $"update-downloading-{language}");
                names.Select(Visible).Should().Equal(false, false, true, false);

                viewModel.ErrorText = LocalizationManager.Instance["Update_CloseWindowsFirst"];
                viewModel.Step = UpdateStep.Failed;
                Snapshot(window, $"update-failed-{language}");
                names.Select(Visible).Should().Equal(false, true, false, true);
                window.Close();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the "new version" pop-up renders and closes through its button.
    /// </summary>
    [Fact]
    public async Task UpdateNoticeWindow_Shown_ClosesThroughViewModel()
    {
        await Session.Dispatch(
            () =>
            {
                LocalizationManager.Instance.SetPreference("zh-Hans");
                var presenter = new AvaloniaUpdateNoticePresenter();
                var opened = 0;
                presenter.Show(new UpdateNoticeViewModel("2.0.0", LocalizationManager.Instance, () => opened++, presenter.Close));
                var window = presenter.Window!;
                Snapshot(window, "update-notice-zh-Hans");

                window.IsVisible.Should().BeTrue();
                var open = window.FindControl<Button>("OpenButton")!;
                open.Command!.Execute(null);

                opened.Should().Be(1);
                presenter.Window.Should().BeNull();
                window.IsVisible.Should().BeFalse();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Builds an AI page over fakes.
    /// </summary>
    /// <returns>The view model.</returns>
    private static AiSettingsViewModel CreateAiPage()
    {
        return new AiSettingsViewModel(
            new Swiftlet.Application.Ai.DisabledAiSettings(), new FakeDispatcher(), new FakeDialogService(), LocalizationManager.Instance);
    }

    /// <summary>
    /// Verifies the sidebar has no "AI" and "About" entries when there is nothing to show on them.
    /// </summary>
    [Fact]
    public async Task SettingsWindow_NoAboutPage_HidesItsEntry()
    {
        await Session.Dispatch(
            () =>
            {
                var viewModel = new SettingsViewModel(new FakeAppSettings(), LocalizationManager.Instance, new FakeRemoteImageRules());
                var window = new SettingsWindow { DataContext = viewModel };
                Render(window, "settings-no-about", "en");

                window.GetVisualDescendants().OfType<TabItem>().Select(i => i.IsEffectivelyVisible)
                    .Should().Equal(true, true, true, true, true, true, false, false);
                window.Close();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the AI page lists the services with their buttons, has one drop-down per feature that assigns it, and
    /// allows the automatic classification only once classifying has a service.
    /// </summary>
    /// <param name="language">The UI language.</param>
    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("en")]
    public async Task SettingsWindow_AiPage_ListsServicesAndAssignsFeatures(string language)
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var settings = new Swiftlet.Application.Ai.DisabledAiSettings();
                var profile = AiAssistViewModelTests.Ready().Profiles[0];
                settings.SetAi(new Swiftlet.Application.Ai.AiConfiguration(
                    [profile, profile with { Id = Guid.NewGuid(), Name = "Local model" }],
                    new Swiftlet.Application.Ai.AiAssignments(Summary: profile.Id)));
                var dispatcher = new FakeDispatcher();
                dispatcher.On<Swiftlet.Application.Ai.AssignAiFeatureCommand>(c =>
                {
                    settings.SetAi(settings.Ai with { Assignments = settings.Ai.Assignments.With(c.Feature, c.ProfileId) });
                    return Mediator.Unit.Value;
                });
                var ai = new AiSettingsViewModel(settings, dispatcher, new FakeDialogService(), LocalizationManager.Instance);
                var viewModel = new SettingsViewModel(
                    new FakeAppSettings(), LocalizationManager.Instance, new FakeRemoteImageRules(), ai: ai);
                var window = new SettingsWindow { DataContext = viewModel };
                Render(window, $"settings-ai-{language}", language);
                SelectSettingsPage(window, 6, $"settings-ai-page-{language}");

                var page = window.GetVisualDescendants().OfType<Swiftlet.Desktop.Views.SettingsPages.AiPage>().Single();
                page.FindControl<ItemsControl>("ProfileList")!.GetVisualDescendants().OfType<Button>()
                    .Should().HaveCount(4, "each service can be edited and deleted");
                var choices = page.FindControl<ItemsControl>("FeatureList")!.GetVisualDescendants().OfType<ComboBox>().ToList();
                choices.Select(c => c.SelectedIndex).Should().Equal(1, 0, 0, 0);
                var automatic = page.GetVisualDescendants().OfType<CheckBox>().ToList();
                automatic.Should().OnlyContain(b => !b.IsEffectivelyEnabled);

                choices[3].SelectedIndex = 2;
                await ai.Saving;

                settings.Ai.Assignments.Classification.Should().Be(settings.Ai.Profiles[1].Id);
                choices[3].SelectedIndex.Should().Be(2);
                automatic[0].IsEffectivelyEnabled.Should().BeTrue();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies a drop-down goes back to what is stored when the choice cannot be saved, even though the failure comes
    /// while the control is still applying the choice (the view model test cannot show that).
    /// </summary>
    [Fact]
    public async Task SettingsWindow_AiAssignmentFails_PutsTheDropDownBack()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var settings = new Swiftlet.Application.Ai.DisabledAiSettings();
                settings.SetAi(new Swiftlet.Application.Ai.AiConfiguration(
                    AiAssistViewModelTests.Ready().Profiles, new Swiftlet.Application.Ai.AiAssignments()));
                var dispatcher = new FakeDispatcher();
                dispatcher.On<Swiftlet.Application.Ai.AssignAiFeatureCommand>(_ => throw new IOException("disk full"));
                var ai = new AiSettingsViewModel(settings, dispatcher, new FakeDialogService(), LocalizationManager.Instance);
                var viewModel = new SettingsViewModel(
                    new FakeAppSettings(), LocalizationManager.Instance, new FakeRemoteImageRules(), ai: ai);
                var window = new SettingsWindow { DataContext = viewModel };
                Render(window, "settings-ai-failed", "en");
                SelectSettingsPage(window, 6, "settings-ai-failed-page");
                var choice = window.GetVisualDescendants().OfType<Swiftlet.Desktop.Views.SettingsPages.AiPage>().Single()
                    .FindControl<ItemsControl>("FeatureList")!.GetVisualDescendants().OfType<ComboBox>().First();

                choice.SelectedIndex = 1;
                await ai.Saving;

                ai.ErrorText.Should().Contain("disk full");
                choice.SelectedIndex.Should().Be(0);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the dialog of an AI service shows its fields and buttons, in both languages.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="save">The expected caption of the save button.</param>
    [Theory]
    [InlineData("zh-Hans", "测试并保存")]
    [InlineData("en", "Test and save")]
    public async Task AiProfileWindow_NewService_ShowsTheForm(string language, string save)
    {
        await Session.Dispatch(
            () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var dispatcher = new FakeDispatcher();
                dispatcher.On<Swiftlet.Application.Ai.HasAiKeyQuery>(_ => false);
                var viewModel = new AiProfileViewModel(
                    new Swiftlet.Application.Ai.DisabledAiSettings(), dispatcher, new FakeDialogService(),
                    LocalizationManager.Instance, null);
                var window = new AiProfileWindow { DataContext = viewModel };
                Render(window, $"ai-profile-{language}", language);

                window.FindControl<TextBox>("NameBox")!.IsEffectivelyVisible.Should().BeTrue();
                var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Command == viewModel.SaveCommand);
                button.Content.Should().Be(save);
                window.GetVisualDescendants().OfType<ComboBox>().Single(c => c.IsEditable && c.IsEffectivelyVisible)
                    .Text.Should().Be("claude-opus-5-5");
                button.TranslatePoint(new Point(0, button.Bounds.Height), window)!.Value.Y
                    .Should().BeLessThanOrEqualTo(window.Bounds.Height);
                window.Close();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Shows a page of the settings window and optionally saves a snapshot.
    /// </summary>
    /// <param name="window">The settings window.</param>
    /// <param name="index">The position of the page in the sidebar.</param>
    /// <param name="name">The snapshot file name without extension.</param>
    private static void SelectSettingsPage(Window window, int index, string name)
    {
        window.GetVisualDescendants().OfType<TabControl>().Single().SelectedIndex = index;
        Snapshot(window, name);
    }

    /// <summary>
    /// Verifies the AI buttons of the reading pane open a panel above the mail that shows the answer, and that they are
    /// absent without AI.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="summarize">The expected caption of the summary button.</param>
    /// <param name="title">The expected title of the panel.</param>
    [Theory]
    [InlineData("zh-Hans", "摘要", "邮件摘要")]
    [InlineData("en", "Summarize", "Summary")]
    public async Task MainWindow_AiSummary_ShowsPanelAboveTheMail(string language, string summarize, string title)
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var scenario = new MainWindowViewModelTests.Scenario(withAi: true);
                scenario.Localizer.SetPreference(language);
                scenario.Dispatcher.OnStream<Swiftlet.Application.Ai.SummarizeMessageQuery, Swiftlet.Application.Ai.AiOutput>(
                    (_, token) => AiAssistViewModelTests.Parts(
                        [
                            new(Swiftlet.Application.Ai.AiOutputKind.InputTruncated),
                            new(Swiftlet.Application.Ai.AiOutputKind.Text, "The answer of the model.\n- one point\n- another"),
                        ],
                        token));
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                var window = new MainWindow { DataContext = scenario.ViewModel, Width = 1900, Height = 900 };
                Render(window, $"main-window-ai-closed-{language}", language);
                UiQueries.ExpandReaderActions(window);

                window.GetVisualDescendants().OfType<AiPanel>().Single().IsVisible.Should().BeFalse();
                var button = window.GetVisualDescendants().OfType<Button>().Single(b => UiQueries.Caption(b) == summarize);
                button.IsEffectivelyVisible.Should().BeTrue();
                button.Command!.Execute(null);
                await scenario.ViewModel.AiAssist!.Running;
                Snapshot(window, $"main-window-ai-open-{language}");

                var panel = window.GetVisualDescendants().OfType<AiPanel>().Single();
                panel.IsEffectivelyVisible.Should().BeTrue();
                panel.GetVisualDescendants().OfType<TextBlock>().Select(b => b.Text).Should().Contain(title);
                var result = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "AiResultText");
                result.Classes.Should().Contain("flat", "a focused result box draws no blue frame");
                result.IsEffectivelyVisible.Should().BeTrue("the answer takes the place of the mail body");
                result.Text.Should().StartWith("The answer of the model.");
                result.Bounds.Height.Should().BeGreaterThan(100, "the answer is not squeezed into a small box");
                window.GetVisualDescendants().OfType<Swiftlet.Desktop.Controls.HtmlBodyView>().Single().IsEffectivelyVisible
                    .Should().BeFalse("the mail body is hidden while the answer is shown");
                var toggle = panel.GetVisualDescendants().OfType<Button>().Single(b => b.Command == scenario.ViewModel.AiAssist!.ToggleOriginalCommand);
                toggle.Command!.Execute(null);
                result.IsEffectivelyVisible.Should().BeFalse("the original is shown again");
                panel.GetVisualDescendants().OfType<RadioButton>().Select(b => b.IsChecked)
                    .Should().Equal(language == "zh-Hans", false, language == "en");
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the reading pane offers no AI actions without AI.
    /// </summary>
    [Fact]
    public async Task MainWindow_WithoutAi_ShowsNoAiActions()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                var window = new MainWindow { DataContext = scenario.ViewModel, Width = 1900, Height = 900 };
                Render(window, "main-window-no-ai", "en");
                UiQueries.ExpandReaderActions(window);

                window.GetVisualDescendants().OfType<Button>()
                    .Where(b => UiQueries.Caption(b) is "Summarize" or "Translate")
                    .Should().HaveCount(2).And.OnlyContain(b => !b.IsEffectivelyVisible);
                window.GetVisualDescendants().OfType<AiPanel>().Single().IsEffectivelyVisible.Should().BeFalse();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the writing help of the compose window previews an answer and fits the narrowest window.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="writing">The expected caption of the writing help button.</param>
    /// <param name="minimum">Whether the window has its smallest size.</param>
    [Theory]
    [InlineData("zh-Hans", "写作辅助", false)]
    [InlineData("en", "Writing help", false)]
    [InlineData("en", "Writing help", true)]
    public async Task ComposeWindow_WritingHelp_PreviewsTheAnswer(string language, string writing, bool minimum)
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var account = TestData.Account();
                var dispatcher = new FakeDispatcher();
                dispatcher.OnStream<Swiftlet.Application.Ai.RewriteTextQuery, Swiftlet.Application.Ai.AiOutput>(
                    (_, token) => AiAssistViewModelTests.Parts(
                        [new(Swiftlet.Application.Ai.AiOutputKind.Text, "A better wording of the text.")], token));
                var settings = new Swiftlet.Application.Ai.DisabledAiSettings();
                settings.SetAi(AiAssistViewModelTests.Ready());
                var request = new ComposeRequest(
                    ComposeMode.Reply, account.Id, "alice@example.com", "Re: Hello", "my text\n\n> quoted", null, "> quoted",
                    Guid.NewGuid());
                var viewModel = new ComposeViewModel(
                    dispatcher, new FakeDialogService(), LocalizationManager.Instance, [account], request, ai: settings);
                var window = new ComposeWindow { DataContext = viewModel };
                if (minimum)
                {
                    window.Width = window.MinWidth;
                    window.Height = window.MinHeight;
                }

                var suffix = minimum ? $"{language}-minimum" : language;
                Render(window, $"compose-ai-closed-{suffix}", language);
                var panel = window.GetVisualDescendants().OfType<ComposeAiPanel>().Single();
                panel.IsVisible.Should().BeFalse();

                var toggle = window.GetVisualDescendants().OfType<Button>().Single(b => UiQueries.Caption(b) == writing);
                toggle.Command!.Execute(null);
                viewModel.Assist!.RewriteCommand.Execute(Swiftlet.Application.Ai.AiWritingAction.Polish);
                await viewModel.Assist.Running;
                Snapshot(window, $"compose-ai-open-{suffix}");

                panel.IsEffectivelyVisible.Should().BeTrue();
                panel.GetVisualDescendants().OfType<SelectableTextBlock>().Single().Text
                    .Should().Be("A better wording of the text.");
                panel.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)
                    .Should().HaveCount(11, "the draft button, seven rewrites and what to do with the answer");
                var send = window.GetVisualDescendants().OfType<Button>().Single(b => b.Command == viewModel.SendCommand);
                send.TranslatePoint(new Point(0, send.Bounds.Height), window)!.Value.Y
                    .Should().BeLessThanOrEqualTo(window.Bounds.Height);
                var body = window.FindControl<TextBox>("BodyBox")!;
                body.Bounds.Height.Should().BeGreaterThan(30);
                body.TranslatePoint(new Point(0, body.Bounds.Height), window)!.Value.Y
                    .Should().BeLessThanOrEqualTo(panel.TranslatePoint(new Point(0, 0), window)!.Value.Y, "the panel covers no text");

                toggle.Command!.Execute(null);
                window.MinHeight.Should().Be(420);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the classification dialog lists the suggestions, in both languages.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="suggestion">The expected label suggestion.</param>
    [Theory]
    [InlineData("zh-Hans", "标签：Work")]
    [InlineData("en", "Label: Work")]
    public async Task ClassifyWindow_Suggestions_AreShown(string language, string suggestion)
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var scenario = new MainWindowViewModelTests.Scenario(withAi: true);
                scenario.Localizer.SetPreference(language);
                scenario.Dispatcher.OnStream<Swiftlet.Application.Ai.ClassifyMessagesQuery, Swiftlet.Application.Ai.MessageClassification>(
                    (query, token) => ClassifyViewModelTests.Results(
                        [
                            new(
                                query.Messages[0],
                                Swiftlet.Application.Ai.ClassificationStatus.Suggested,
                                [scenario.Work.Id]),
                            new(query.Messages[1], Swiftlet.Application.Ai.ClassificationStatus.NoSuggestion, []),
                        ],
                        token));
                await scenario.StartAsync();

                var viewModel = new Swiftlet.Desktop.ViewModels.Ai.ClassifyViewModel(
                    scenario.Dispatcher, LocalizationManager.Instance, scenario.Messages, [scenario.Work]);
                var window = new ClassifyWindow { DataContext = viewModel };
                Render(window, $"classify-{language}", language);
                viewModel.Start();
                await viewModel.Running;
                Snapshot(window, $"classify-results-{language}");

                window.GetVisualDescendants().OfType<CheckBox>()
                    .Select(c => c.GetVisualDescendants().OfType<TextBlock>().First().Text)
                    .Should().HaveCount(1).And.Contain(suggestion);
                window.GetVisualDescendants().OfType<Button>()
                    .Single(b => b.Command == viewModel.ApplyCommand).IsEffectivelyEnabled.Should().BeTrue();
                window.Close();
                viewModel.Dispose();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the toolbar label flyout lists the labels and ticking one sends the set-label command.
    /// </summary>
    [Fact]
    public async Task MainWindow_LabelsFlyout_TickingLabelSendsCommand()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                var window = new MainWindow { DataContext = scenario.ViewModel, Width = 1900, Height = 900 };
                Render(window, "main-window-labels-flyout", "en");
                UiQueries.ExpandReaderActions(window);

                var button = window.GetVisualDescendants().OfType<Button>().Single(b => UiQueries.Caption(b) == "Labels");
                button.IsEnabled.Should().BeTrue();
                button.Flyout!.ShowAt(button);
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                var popupRoot = button.Flyout.IsOpen ? ((Flyout)button.Flyout).Content as Control : null;
                popupRoot.Should().NotBeNull();
                var check = popupRoot!.GetVisualDescendants().OfType<CheckBox>().Single();
                check.IsChecked = true;
                check.Command!.Execute(check.CommandParameter);
                await scenario.ViewModel.WhenIdleAsync();

                scenario.Dispatcher.Sent<Swiftlet.Application.Labels.SetMessageLabelCommand>().Should().ContainSingle().Which.Assigned.Should().BeTrue();
                button.Flyout.Hide();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies account nodes carry a context menu whose commands reach the window view model, offering re-sign-in for OAuth accounts only.
    /// </summary>
    [Fact]
    public async Task MainWindow_AccountNodeContextMenu_OffersSettingsDeleteAndOAuthOnlyReauthenticate()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                var oauth = TestData.OAuthAccount();
                scenario.Dispatcher.On<Swiftlet.Application.Queries.GetAccountsQuery>(_ => new List<Swiftlet.Domain.Accounts.MailAccount> { scenario.Account, oauth });
                scenario.Dispatcher.On<Swiftlet.Application.Accounts.ReauthenticateOAuthAccountCommand>(_ => Mediator.Unit.Value);
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-account-menu", "en");

                var passwordMenu = OpenAccountMenu(window, scenario.ViewModel.Accounts[0]);
                passwordMenu.Items.OfType<MenuItem>().Where(i => i.IsVisible).Select(i => i.Header).Should().Equal("Sync this account", "Account settings…", "Remove account");
                passwordMenu.Close();
                var oauthMenu = OpenAccountMenu(window, scenario.ViewModel.Accounts[1]);
                var items = oauthMenu.Items.OfType<MenuItem>().Where(i => i.IsVisible).ToList();
                items.Select(i => i.Header).Should().Equal("Sync this account", "Account settings…", "Remove account", "Re-sign in");
                items.Should().OnlyContain(i => i.Command != null && i.CommandParameter != null);
                items[3].Command!.Execute(items[3].CommandParameter);
                await scenario.ViewModel.WhenIdleAsync();

                scenario.Dispatcher.Sent<Swiftlet.Application.Accounts.ReauthenticateOAuthAccountCommand>()
                    .Should().ContainSingle().Which.AccountId.Should().Be(oauth.Id);
                oauthMenu.Close();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies a label and a group in the tree offer edit and delete, the "Labels" section none, and the entries run the commands.
    /// </summary>
    [Fact]
    public async Task MainWindow_LabelTreeContextMenus_OfferEditAndDelete()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                scenario.Dispatcher.On<Swiftlet.Application.Labels.GetLabelsQuery>(_ => (IReadOnlyList<Swiftlet.Domain.Labels.Label>)new List<Swiftlet.Domain.Labels.Label>
                {
                    Swiftlet.Domain.Labels.Label.Create("Work/Projects", "#E53935"),
                });
                scenario.Dispatcher.On<Swiftlet.Application.Labels.DeleteLabelGroupCommand>(_ => 1);
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-label-menus", "en");
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                var section = scenario.ViewModel.LabelSection!;

                var label = scenario.ViewModel.LabelNodes.Single();
                var labelMenu = OpenTreeMenu(window, label);
                var labelItems = labelMenu.Items.OfType<MenuItem>().ToList();
                labelItems.Select(i => i.Header).Should().Equal("Edit label…", "Delete label");
                labelItems.Should().OnlyContain(i => i.Command != null && i.CommandParameter != null);
                labelMenu.Close();

                var group = section.Children.OfType<LabelGroupNodeViewModel>().Single();
                var groupMenu = OpenTreeMenu(window, group);
                var groupItems = groupMenu.Items.OfType<MenuItem>().ToList();
                groupItems.Select(i => i.Header).Should().Equal("Rename group…", "Delete group…");
                Snapshot(window, "main-window-label-group-menu");
                scenario.Dialogs.ConfirmResult = true;
                groupItems[1].Command!.Execute(groupItems[1].CommandParameter);
                await scenario.ViewModel.WhenIdleAsync();
                scenario.Dispatcher.Sent<Swiftlet.Application.Labels.DeleteLabelGroupCommand>().Should().ContainSingle().Which.Path.Should().Be("Work");
                groupMenu.Close();
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var sectionMenu = OpenTreeMenu(window, scenario.ViewModel.LabelSection!);
                var sectionItems = sectionMenu.Items.OfType<MenuItem>().ToList();
                sectionItems.Select(i => i.Header).Should().Equal("Manage labels…");
                sectionItems[0].Command!.Execute(sectionItems[0].CommandParameter);
                await scenario.ViewModel.WhenIdleAsync();
                scenario.Dialogs.LabelManagerCalls.Should().Be(1);
                sectionMenu.Close();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies selecting the "Labels" node shows the overview page in place of the list, and that labels with unread mail
    /// get a badge and a bold name in the tree.
    /// </summary>
    [Fact]
    public async Task MainWindow_LabelsNode_ShowsOverviewPageAndBoldUnreadLabels()
    {
        await DispatchAsync(
            async () =>
            {
                foreach (var language in (string[])["en", "zh-Hans"])
                {
                    LocalizationManager.Instance.SetPreference(language);
                    var scenario = new MainWindowViewModelTests.Scenario();
                    scenario.Localizer.SetPreference(language);
                    var work = Swiftlet.Domain.Labels.Label.Create("Work", "#E53935");
                    var projects = Swiftlet.Domain.Labels.Label.Create("Work/Projects", "#1E88E5");
                    var travel = Swiftlet.Domain.Labels.Label.Create("Travel", "#43A047");
                    scenario.Dispatcher.On<Swiftlet.Application.Labels.GetLabelsQuery>(_ => (IReadOnlyList<Swiftlet.Domain.Labels.Label>)new List<Swiftlet.Domain.Labels.Label> { work, projects, travel });
                    scenario.Messages[0].AddLabel(work);
                    scenario.Messages[0].AddLabel(projects);
                    scenario.Messages[1].AddLabel(travel);
                    scenario.Messages[1].SetRead(true);
                    await scenario.StartAsync();
                    var window = new MainWindow { DataContext = scenario.ViewModel };
                    Render(window, $"main-window-labels-tree-{language}", language);
                    window.UpdateLayout();

                    var badges = window.GetVisualDescendants().OfType<TextBlock>()
                        .Where(t => t.Classes.Contains("badge") && t.IsVisible).ToList();
                    badges.Should().NotBeEmpty();
                    var bold = window.GetVisualDescendants().OfType<TextBlock>()
                        .Where(t => t.Classes.Contains("unread") && (t.Text is "Work" or "Projects")).ToList();
                    bold.Should().NotBeEmpty("a label with unread mail is drawn bold");
                    window.GetVisualDescendants().OfType<TextBlock>()
                        .Where(t => t.Text == "Travel").Should().OnlyContain(t => !t.Classes.Contains("unread"));

                    scenario.ViewModel.SelectedNode = scenario.ViewModel.LabelSection;
                    await scenario.ViewModel.WhenIdleAsync();
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();

                    var pane = window.FindControl<Border>("LabelsPane")!;
                    pane.IsVisible.Should().BeTrue();
                    window.FindControl<Border>("MessagePane")!.IsVisible.Should().BeFalse();
                    window.FindControl<Border>("ReaderPane")!.IsVisible.Should().BeFalse();
                    window.FindControl<Border>("AccountPane")!.IsVisible.Should().BeFalse();
                    window.FindControl<Grid>("SearchBar")!.IsVisible.Should().BeFalse();
                    var page = pane.GetVisualDescendants().OfType<LabelsPage>().Should().ContainSingle().Subject;
                    page.GetVisualDescendants().OfType<Button>().Should().Contain(b => b.Command == scenario.ViewModel.LabelsPage!.ManageCommand);
                    var labelList = page.FindControl<ItemsControl>("LabelList")!;
                    window.Width = 1200;
                    window.UpdateLayout();
                    labelList.ItemsPanelRoot.Should().BeOfType<WrapPanel>("labels flow into several columns");
                    var tiles = labelList.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("labelRow")).ToList();
                    tiles.Should().HaveCount(3);
                    tiles.Select(t => t.TranslatePoint(default, labelList)!.Value.X).Distinct()
                        .Should().HaveCountGreaterThan(1, "a wide pane shows more than one column of labels");
                    var unreadTexts = labelList.GetVisualDescendants().OfType<TextBlock>().Where(b => b.IsVisible && b.Text == "(1)").ToList();
                    unreadTexts.Should().NotBeEmpty("a label with unread mail shows (unread) before its total");
                    labelList.GetVisualDescendants().OfType<TextBlock>().Where(b => b.IsVisible && b.Text is "(0)")
                        .Should().BeEmpty("a label without unread mail shows only its total");
                    window.Width = 480;
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    foreach (var tile in tiles)
                    {
                        tile.Bounds.Right.Should().BeLessThanOrEqualTo(labelList.Bounds.Width + 0.5, "a tile never overflows a narrow pane");
                    }

                    tiles.Select(t => t.TranslatePoint(default, labelList)!.Value.X).Distinct()
                        .Should().HaveCount(1, "a narrow pane shows one column");
                    window.Width = 1200;
                    window.UpdateLayout();
                    AssertStatisticsCentered(page);
                    Snapshot(window, $"main-window-labels-page-{language}");
                    window.Close();
                }
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies that every statistic of a dashboard card is a figure centered over its caption.
    /// </summary>
    /// <param name="card">The control holding the statistics.</param>
    private static void AssertStatisticsCentered(Control card)
    {
        var panels = card.GetVisualDescendants().OfType<StackPanel>().Where(p => p.Classes.Contains("stat")).ToList();
        panels.Should().HaveCount(3);
        foreach (var panel in panels)
        {
            var texts = panel.Children.OfType<TextBlock>().ToList();
            texts.Should().HaveCount(2);
            var centers = texts.Select(t => t.TranslatePoint(new Point(t.Bounds.Width / 2, 0), card)!.Value.X).ToList();
            centers[0].Should().BeApproximately(centers[1], 0.5, "the figure sits over the middle of its caption");
        }
    }

    /// <summary>
    /// Verifies the local drafts page lists the drafts as rows, shows the empty state without any, and a double click or
    /// the Enter and Delete keys act on the selected row.
    /// </summary>
    [Fact]
    public async Task MainWindow_LocalDraftsPage_ShowsRowsAndActsOnKeys()
    {
        await DispatchAsync(
            async () =>
            {
                foreach (var language in (string[])["en", "zh-Hans"])
                {
                    LocalizationManager.Instance.SetPreference(language);
                    var scenario = new MainWindowViewModelTests.Scenario();
                    scenario.Localizer.SetPreference(language);
                    var drafts = new List<Swiftlet.Domain.Drafts.LocalDraftSummary>
                    {
                        new(Guid.NewGuid(), scenario.Account.Id, "Weekend plans", "bob@example.com, carol@example.com", DateTimeOffset.UtcNow, "Hi Bob, are you free on Saturday to look at the new flat together?", true),
                        new(Guid.NewGuid(), scenario.Account.Id, string.Empty, string.Empty, DateTimeOffset.UtcNow.AddDays(-3)),
                    };
                    scenario.Dispatcher.On<Swiftlet.Application.Sending.GetLocalDraftCountsQuery>(_ => (IReadOnlyDictionary<Guid, int>)new Dictionary<Guid, int> { [scenario.Account.Id] = drafts.Count });
                    scenario.Dispatcher.On<Swiftlet.Application.Sending.GetLocalDraftsQuery>(_ => (IReadOnlyList<Swiftlet.Domain.Drafts.LocalDraftSummary>)drafts.ToList());
                    scenario.Dialogs.ConfirmResult = false;
                    await scenario.StartAsync();
                    var window = new MainWindow { DataContext = scenario.ViewModel };
                    Render(window, $"main-window-local-drafts-tree-{language}", language);

                    scenario.ViewModel.SelectedNode = scenario.ViewModel.LocalDraftsNode;
                    await scenario.ViewModel.WhenIdleAsync();
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();

                    var pane = window.FindControl<Border>("LocalDraftsPane")!;
                    pane.IsVisible.Should().BeTrue();
                    window.FindControl<Border>("MessagePane")!.IsVisible.Should().BeFalse();
                    var page = pane.GetVisualDescendants().OfType<LocalDraftsPage>().Should().ContainSingle().Subject;
                    var list = page.FindControl<ListBox>("DraftList")!;
                    list.ItemCount.Should().Be(2);
                    Snapshot(window, $"main-window-local-drafts-page-{language}");

                    // Every draft has the same height, whatever it holds and whether the buttons replace the time.
                    var rowBorders = page.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("draftRow")).ToList();
                    rowBorders.Should().HaveCount(2);
                    rowBorders.Select(b => b.Bounds.Height).Should().AllBeEquivalentTo(88);
                    var hoverPoint = rowBorders[0].TranslatePoint(new Point(rowBorders[0].Bounds.Width / 2, 10), window)!.Value;
                    window.MouseMove(hoverPoint, RawInputModifiers.None);
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    rowBorders[0].GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "Actions").IsVisible.Should().BeTrue();
                    rowBorders.Select(b => b.Bounds.Height).Should().AllBeEquivalentTo(88);

                    var viewModel = scenario.ViewModel.LocalDraftsPage!;
                    list.SelectedIndex = 0;
                    window.UpdateLayout();
                    list.ContainerFromIndex(0)!.Focus();
                    window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
                    Dispatcher.UIThread.RunJobs();
                    scenario.Dialogs.Confirmations.Should().NotBeEmpty("the Delete key asks to delete the selected draft");
                    window.Close();
                }
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the "Labels" row stays without labels, draws no expand arrow, and its menu opens the label manager.
    /// </summary>
    [Fact]
    public async Task MainWindow_NoLabels_SectionRowStaysWithoutArrowAndOpensManager()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                scenario.Dispatcher.On<Swiftlet.Application.Labels.GetLabelsQuery>(_ => (IReadOnlyList<Swiftlet.Domain.Labels.Label>)new List<Swiftlet.Domain.Labels.Label>());
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-no-labels", "en");
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                var section = scenario.ViewModel.LabelSection!;
                var row = window.GetVisualDescendants().OfType<TreeViewItem>().Single(i => ReferenceEquals(i.DataContext, section));
                row.GetVisualDescendants().OfType<ToggleButton>().Where(t => t.IsEffectivelyVisible).Should().BeEmpty();
                row.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).Should().Contain("Labels");

                var menu = OpenTreeMenu(window, section);
                var item = menu.Items.OfType<MenuItem>().Single();
                item.Command!.Execute(item.CommandParameter);
                await scenario.ViewModel.WhenIdleAsync();
                scenario.Dialogs.LabelManagerCalls.Should().Be(1);
                menu.Close();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the label edit dialog shows the color only for a label, and a group has none.
    /// </summary>
    /// <param name="isLabel"><see langword="true"/> to edit a label, <see langword="false"/> to rename a group.</param>
    /// <param name="title">The expected window title.</param>
    [Theory]
    [InlineData(true, "Edit label")]
    [InlineData(false, "Rename group")]
    public async Task EditLabelWindow_Renders(bool isLabel, string title)
    {
        await DispatchAsync(
            () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var viewModel = new EditLabelViewModel(LocalizationManager.Instance, "Work/Projects", isLabel ? "#E53935" : null);
                var window = new EditLabelWindow { DataContext = viewModel };
                Render(window, isLabel ? "edit-label-window" : "edit-group-window", "en");

                window.Title.Should().Be(title);
                window.FindControl<TextBox>("NameBox")!.Text.Should().Be("Work/Projects");
                window.GetVisualDescendants().OfType<ComboBox>().Single().IsVisible.Should().Be(isLabel);
                var buttons = window.GetVisualDescendants().OfType<Button>().Select(b => b.Content as string).ToList();
                buttons.Should().Contain("Save").And.Contain("Cancel");
                var footer = window.GetVisualDescendants().OfType<Button>().Where(b => b.Content is "Save" or "Cancel").ToList();
                footer.Should().OnlyContain(b => b.MinWidth == 88 && b.Bounds.Width >= 88);
                var cancel = footer.Single(b => b.Content is "Cancel");
                var save = footer.Single(b => b.Content is "Save");
                cancel.TranslatePoint(default, window)!.Value.X.Should().BeLessThan(save.TranslatePoint(default, window)!.Value.X);
                window.Close();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the message list allows selecting several messages, which reach the view model, and that Delete removes them.
    /// </summary>
    [Fact]
    public async Task MainWindow_MessageList_MultiSelectionAndDeleteKeyDeleteAll()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                scenario.Dialogs.ConfirmResult = true;
                scenario.Dispatcher.On<Swiftlet.Application.Messages.DeleteMessagesCommand>(c =>
                {
                    scenario.Messages.Clear();
                    return c.Messages.Count;
                });
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-multi-select", "en");
                var list = window.GetVisualDescendants().OfType<ListBox>().Single();

                list.SelectAll();
                Snapshot(window, "main-window-multi-select-all");
                scenario.ViewModel.SelectedMessages.Should().HaveCount(2);
                var first = list.GetVisualDescendants().OfType<ListBoxItem>().First();
                first.Focus();
                window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                await scenario.ViewModel.WhenIdleAsync();

                scenario.Dispatcher.Sent<Swiftlet.Application.Messages.DeleteMessagesCommand>()
                    .Should().ContainSingle().Which.Messages.Should().HaveCount(2);
                scenario.ViewModel.Messages.Should().BeEmpty();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies right-clicking one of several selected messages keeps the selection for the context menu.
    /// </summary>
    [Fact]
    public async Task MainWindow_MessageList_RightClickKeepsMultiSelection()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-right-click", "en");
                var list = window.GetVisualDescendants().OfType<ListBox>().Single();
                list.SelectAll();
                Dispatcher.UIThread.RunJobs();
                var second = list.GetVisualDescendants().OfType<ListBoxItem>().ElementAt(1);
                var point = second.TranslatePoint(new Point(10, 10), window)!.Value;

                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                Dispatcher.UIThread.RunJobs();

                scenario.ViewModel.SelectedMessages.Should().HaveCount(2);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the message context menu lists the target folders, keeping underscores, and a click moves the selection.
    /// </summary>
    [Fact]
    public async Task MainWindow_MessageContextMenu_MovesSelectionToChosenFolder()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                var custom = TestData.Folder(scenario.Account, "my_work", Swiftlet.Domain.Folders.FolderRole.Other);
                scenario.Dispatcher.On<Swiftlet.Application.Queries.GetFoldersQuery>(
                    _ => new List<Swiftlet.Domain.Folders.MailFolder> { scenario.Inbox, custom });
                scenario.Dispatcher.On<Swiftlet.Application.Messages.MoveMessagesCommand>(c =>
                {
                    scenario.Messages.Clear();
                    return c.MessageIds.Count;
                });
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-move-menu", "en");
                var list = window.GetVisualDescendants().OfType<ListBox>().Single();
                list.SelectAll();
                Dispatcher.UIThread.RunJobs();

                // Opened with the mouse, as a user does, so the targets are filled while opening.
                var row = list.GetVisualDescendants().OfType<ListBoxItem>().First();
                var rowPoint = row.TranslatePoint(new Point(10, 10), window)!.Value;
                window.MouseDown(rowPoint, MouseButton.Right);
                window.MouseUp(rowPoint, MouseButton.Right);
                Dispatcher.UIThread.RunJobs();
                var menu = list.ContextMenu!;
                menu.IsOpen.Should().BeTrue();
                Dispatcher.UIThread.RunJobs();
                var move = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Move to"));
                move.IsEffectivelyEnabled.Should().BeTrue();
                move.IsSubMenuOpen = true;
                Dispatcher.UIThread.RunJobs();
                Snapshot(window, "main-window-move-menu-open");
                var entry = (MenuItem)move.ContainerFromIndex(0)!;
                entry.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).Should().Contain("my_work");
                var point = entry.TranslatePoint(new Point(10, 10), window)!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                await scenario.ViewModel.WhenIdleAsync();

                var sent = scenario.Dispatcher.Sent<Swiftlet.Application.Messages.MoveMessagesCommand>().Should().ContainSingle().Which;
                sent.TargetFolderId.Should().Be(custom.Id);
                sent.MessageIds.Should().HaveCount(2);
                scenario.ViewModel.Messages.Should().BeEmpty();
                menu.IsOpen.Should().BeFalse();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the message context menu offers the labels with the manager entry last, and a click labels the selection.
    /// </summary>
    [Fact]
    public async Task MainWindow_MessageContextMenu_LabelsSelection()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-labels-menu", "en");
                var list = window.GetVisualDescendants().OfType<ListBox>().Single();
                list.SelectAll();
                Dispatcher.UIThread.RunJobs();

                var row = list.GetVisualDescendants().OfType<ListBoxItem>().First();
                var rowPoint = row.TranslatePoint(new Point(10, 10), window)!.Value;
                window.MouseDown(rowPoint, MouseButton.Right);
                window.MouseUp(rowPoint, MouseButton.Right);
                Dispatcher.UIThread.RunJobs();
                var menu = list.ContextMenu!;
                menu.IsOpen.Should().BeTrue();
                var labels = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Labels"));
                labels.IsEffectivelyEnabled.Should().BeTrue();
                labels.IsSubMenuOpen = true;
                Dispatcher.UIThread.RunJobs();
                Snapshot(window, "main-window-labels-menu-open");
                var entry = (MenuItem)labels.ContainerFromIndex(0)!;
                entry.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).Should().Contain("Work");
                ((MenuItem)labels.ContainerFromIndex(1)!).GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)
                    .Should().Contain("Manage labels…");
                var point = entry.TranslatePoint(new Point(10, 10), window)!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                await scenario.ViewModel.WhenIdleAsync();

                scenario.Dispatcher.Sent<Swiftlet.Application.Labels.SetMessageLabelCommand>().Should().HaveCount(2)
                    .And.OnlyContain(c => c.Assigned);

                // The menu stays open so that several labels can be changed in one go; the manager entry still closes it.
                menu.IsOpen.Should().BeTrue();
                entry.StaysOpenOnClick.Should().BeTrue();
                ((MenuItem)labels.ContainerFromIndex(1)!).StaysOpenOnClick.Should().BeFalse();
                ((MenuItem)labels.ContainerFromIndex(0)!).IsChecked.Should().BeTrue();

                // Choosing the same entry again through the real control undoes it and keeps the menu open.
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                await scenario.ViewModel.WhenIdleAsync();

                var changes = scenario.Dispatcher.Sent<Swiftlet.Application.Labels.SetMessageLabelCommand>();
                changes.Should().HaveCount(4);
                changes.Count(c => c.Assigned).Should().Be(2);
                changes.Count(c => !c.Assigned).Should().Be(2);
                ((MenuItem)labels.ContainerFromIndex(0)!).IsChecked.Should().BeFalse();
                menu.IsOpen.Should().BeTrue();

                // The manager entry still closes the menu.
                var manage = (MenuItem)labels.ContainerFromIndex(1)!;
                var managePoint = manage.TranslatePoint(new Point(10, 10), window)!.Value;
                window.MouseMove(managePoint);
                window.MouseDown(managePoint, MouseButton.Left);
                window.MouseUp(managePoint, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                menu.IsOpen.Should().BeFalse();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies nested labels render below a foldable "Labels" section, and folding hides the children.
    /// </summary>
    [Fact]
    public async Task MainWindow_NestedLabels_RenderAndFold()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                scenario.Dispatcher.On<Swiftlet.Application.Labels.GetLabelsQuery>(_ => (IReadOnlyList<Swiftlet.Domain.Labels.Label>)new List<Swiftlet.Domain.Labels.Label>
                {
                    Swiftlet.Domain.Labels.Label.Create("Work/Projects", "#E53935"),
                    Swiftlet.Domain.Labels.Label.Create("Work/Invoices", "#1E88E5"),
                });
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-nested-labels", "en");

                static List<string?> Texts(MainWindow w) => [.. w.GetVisualDescendants().OfType<TreeView>().Single()
                    .GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text)];
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Texts(window).Should().Contain("Labels").And.Contain("Work").And.Contain("Projects").And.Contain("Invoices");

                scenario.ViewModel.LabelSection!.Children.Single().IsExpanded = false;
                Dispatcher.UIThread.RunJobs();
                Texts(window).Should().Contain("Work").And.NotContain("Projects");
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the message context menu and the reading pane offer archiving, and the menu entry archives the selection.
    /// </summary>
    [Fact]
    public async Task MainWindow_MessageContextMenu_ArchivesSelection()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                var archive = TestData.Folder(scenario.Account, "Archive", Swiftlet.Domain.Folders.FolderRole.Archive);
                scenario.Dispatcher.On<Swiftlet.Application.Queries.GetFoldersQuery>(
                    _ => new List<Swiftlet.Domain.Folders.MailFolder> { scenario.Inbox, archive });
                scenario.Dispatcher.On<Swiftlet.Application.Messages.MoveMessagesCommand>(c =>
                {
                    scenario.Messages.Clear();
                    return c.MessageIds.Count;
                });
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel, Width = 1900, Height = 900 };
                Render(window, "main-window-archive", "en");
                var list = window.GetVisualDescendants().OfType<ListBox>().Single();
                list.SelectAll();
                Dispatcher.UIThread.RunJobs();
                UiQueries.ExpandReaderActions(window);
                Snapshot(window, "main-window-archive-selected");
                window.GetVisualDescendants().OfType<Button>()
                    .Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Archive")
                    .IsEffectivelyEnabled.Should().BeTrue();

                var row = list.GetVisualDescendants().OfType<ListBoxItem>().First();
                var rowPoint = row.TranslatePoint(new Point(10, 10), window)!.Value;
                window.MouseDown(rowPoint, MouseButton.Right);
                window.MouseUp(rowPoint, MouseButton.Right);
                Dispatcher.UIThread.RunJobs();
                var entry = list.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Archive"));
                Snapshot(window, "main-window-archive-menu-open");
                entry.IsEffectivelyEnabled.Should().BeTrue();
                var point = entry.TranslatePoint(new Point(10, 10), window)!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                await scenario.ViewModel.WhenIdleAsync();

                var sent = scenario.Dispatcher.Sent<Swiftlet.Application.Messages.MoveMessagesCommand>().Should().ContainSingle().Which;
                sent.TargetFolderId.Should().Be(archive.Id);
                sent.MessageIds.Should().HaveCount(2);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies a right-click selects a message without marking it read, a left click then reads it, and the menu entry
    /// marks it unread again.
    /// </summary>
    [Fact]
    public async Task MainWindow_MessageContextMenu_MarksMessageUnread()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-unread-menu", "en");
                var list = window.GetVisualDescendants().OfType<ListBox>().Single();

                var row = list.GetVisualDescendants().OfType<ListBoxItem>().First();
                var rowPoint = row.TranslatePoint(new Point(10, 10), window)!.Value;
                window.MouseDown(rowPoint, MouseButton.Right);
                window.MouseUp(rowPoint, MouseButton.Right);
                Dispatcher.UIThread.RunJobs();
                await scenario.ViewModel.WhenIdleAsync();
                var entry = list.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Mark as unread"));
                var selected = scenario.ViewModel.SelectedMessage!;
                selected.IsUnread.Should().BeTrue();
                entry.IsEffectivelyEnabled.Should().BeFalse();
                list.ContextMenu.Close();
                Dispatcher.UIThread.RunJobs();

                window.MouseDown(rowPoint, MouseButton.Left);
                window.MouseUp(rowPoint, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                await scenario.ViewModel.WhenIdleAsync();
                selected.IsRead.Should().BeTrue();

                window.MouseDown(rowPoint, MouseButton.Right);
                window.MouseUp(rowPoint, MouseButton.Right);
                Dispatcher.UIThread.RunJobs();
                entry.IsEffectivelyEnabled.Should().BeTrue();
                var point = entry.TranslatePoint(new Point(10, 10), window)!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                await scenario.ViewModel.WhenIdleAsync();

                scenario.Dispatcher.Sent<Swiftlet.Application.Messages.SetMessageReadCommand>()
                    .Last().IsRead.Should().BeFalse();
                scenario.ViewModel.SelectedMessage!.IsUnread.Should().BeTrue();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies folder nodes offer marking all as read while they have unread mail, and deleting all messages except for All Mail.
    /// </summary>
    [Fact]
    public async Task MainWindow_FolderNodeContextMenu_OffersDeleteAllExceptForAllMail()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                var allMail = TestData.Folder(scenario.Account, "All", Swiftlet.Domain.Folders.FolderRole.AllMail);
                scenario.Dispatcher.On<Swiftlet.Application.Queries.GetFoldersQuery>(
                    _ => new List<Swiftlet.Domain.Folders.MailFolder> { scenario.Inbox, allMail });
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-folder-menu", "en");

                var tree = window.GetVisualDescendants().OfType<TreeView>().Single();
                foreach (var folder in scenario.ViewModel.Accounts[0].Folders)
                {
                    var row = UiQueries.MenuOwner(tree, folder);
                    var menu = row.ContextMenu!;
                    menu.Open(row);
                    Dispatcher.UIThread.RunJobs();
                    var items = menu.Items.OfType<MenuItem>().Where(i => i.IsVisible).ToList();
                    items.Select(i => i.Header).Should().Equal("Mark all as read", "Delete all messages");
                    items[0].IsEffectivelyEnabled.Should().Be(folder.HasUnread);
                    items[1].IsEffectivelyEnabled.Should().Be(folder.CanEmpty);
                    items.Should().OnlyContain(i => ReferenceEquals(i.CommandParameter, folder));
                    menu.Close();
                }

                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the node of a folder the server no longer lists shows the mark and a menu that only offers deleting the folder.
    /// </summary>
    [Fact]
    public async Task MainWindow_FolderDeletedOnServer_ShowsMarkAndOnlyOffersDeleteFolder()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                var gone = TestData.Folder(scenario.Account, "Important", Swiftlet.Domain.Folders.FolderRole.Other);
                gone.MarkDeletedOnServer();
                scenario.Dispatcher.On<Swiftlet.Application.Queries.GetFoldersQuery>(
                    _ => new List<Swiftlet.Domain.Folders.MailFolder> { scenario.Inbox, gone });
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-folder-deleted-on-server", "en");
                var node = scenario.ViewModel.Accounts[0].Folders.Single(f => f.Folder.Id == gone.Id);
                var tree = window.GetVisualDescendants().OfType<TreeView>().Single();

                var row = UiQueries.MenuOwner(tree, node);
                var menu = row.ContextMenu!;
                menu.Open(row);
                Dispatcher.UIThread.RunJobs();
                var items = menu.Items.OfType<MenuItem>().Where(i => i.IsVisible).ToList();
                items.Select(i => i.Header).Should().Equal("Mark all as read", "Delete all messages", "Delete folder");
                items[0].IsEffectivelyEnabled.Should().BeFalse();
                items[1].IsEffectivelyEnabled.Should().BeFalse();
                items[2].IsEffectivelyEnabled.Should().BeTrue();
                menu.Close();

                var marks = window.GetVisualDescendants().OfType<PathIcon>()
                    .Where(i => i.DataContext == node && i.IsEffectivelyVisible && ToolTip.GetTip(i) is not null).ToList();
                marks.Should().ContainSingle();
                ToolTip.GetTip(marks[0]).Should().Be(LocalizationManager.Instance["Folder_DeletedOnServerTip"]);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the sidebar offers composing, adding an account and the settings, and the language picker left the window.
    /// </summary>
    [Fact]
    public async Task MainWindow_Sidebar_HoldsTheGlobalActions()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel, Width = 1900, Height = 900 };
                Render(window, "main-window-sidebar", "en");
                UiQueries.ExpandReaderActions(window);

                var sidebar = window.FindControl<Control>("Sidebar")!;
                UiQueries.ButtonCaptions(sidebar).Should().Contain(["Compose", "Add account", "Settings"]);
                UiQueries.ButtonCaptions(window.FindControl<Control>("TopBar")!).Should().Contain("Sync");
                UiQueries.ButtonCaptions(UiQueries.ReaderActions(window)!)
                    .Should().Contain(["Reply", "Forward", "Star", "Labels", "View in browser", "Delete"]);
                window.GetVisualDescendants().OfType<ComboBox>().Should().BeEmpty();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the top row holds the search, which leaves with the message list while the account page is shown, and
    /// stays clear of the window buttons in the narrowest window.
    /// </summary>
    [Fact]
    public async Task MainWindow_TopBar_HoldsSearchAndHidesItOnAccountPage()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel, Width = 800, Height = 480 };
                Render(window, "main-window-top-bar", "en");

                var bar = window.FindControl<Control>("TopBar")!;
                var search = window.FindControl<Control>("SearchBar")!;
                search.GetVisualDescendants().OfType<TextBox>().Single().PlaceholderText.Should().Be("Search mail");
                bar.GetVisualDescendants().Should().Contain(window.FindControl<ToggleButton>("FilterToggle")!);
                search.IsEffectivelyVisible.Should().BeTrue();
                search.Bounds.Width.Should().BeGreaterThanOrEqualTo(300);
                search.TranslatePoint(new Point(search.Bounds.Width, 0), window)!.Value.X
                    .Should().BeLessThanOrEqualTo(800 - 144, "the window buttons are drawn there");

                scenario.ViewModel.SelectedNode = scenario.ViewModel.Accounts[0];
                await scenario.ViewModel.WhenIdleAsync();
                Dispatcher.UIThread.RunJobs();

                bar.IsEffectivelyVisible.Should().BeTrue();
                search.IsEffectivelyVisible.Should().BeFalse();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the panes are rounded panels with a gap around them, while the sidebar lies on the window itself.
    /// </summary>
    [Fact]
    public async Task MainWindow_Panes_AreSeparateRoundedPanels()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-panels");

                var sidebar = window.FindControl<Border>("Sidebar")!;
                var list = window.FindControl<Border>("MessagePane")!;
                var reader = window.FindControl<Border>("ReaderPane")!;
                foreach (var pane in (Border[])[list, reader, window.FindControl<Border>("AccountPane")!])
                {
                    pane.Classes.Should().Contain("pane", pane.Name);
                    pane.CornerRadius.Should().Be(new CornerRadius(12), pane.Name);
                    pane.BorderThickness.Should().Be(new Thickness(1), pane.Name);
                }

                sidebar.BorderThickness.Should().Be(default(Thickness));
                (list.Bounds.Left - sidebar.Bounds.Right).Should().BeApproximately(8, 1);
                (reader.Bounds.Left - list.Bounds.Right).Should().BeApproximately(8, 1);
                (window.ClientSize.Width - reader.Bounds.Right).Should().BeApproximately(8, 1);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the content moves into the title bar only where that is supported, keeping the three window buttons.
    /// </summary>
    /// <param name="supported">Whether the platform supports it.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MergedTitleBar_Apply_ExtendsOnlyWhereSupported(bool supported)
    {
        await DispatchAsync(
            () =>
            {
                var window = new Window();

                Swiftlet.Desktop.Hosting.MergedTitleBar.Apply(window, supported);

                window.ExtendClientAreaToDecorationsHint.Should().Be(supported);
                var buttons = Avalonia.Controls.Chrome.WindowDrawnDecorations.GetTitleBarDecorations(window);
                if (supported)
                {
                    window.ExtendClientAreaTitleBarHeightHint.Should().Be(48);
                    buttons.Should().Be(
                        Avalonia.Controls.Chrome.TitleBarDecorations.MinimizeButton
                        | Avalonia.Controls.Chrome.TitleBarDecorations.MaximizeButton
                        | Avalonia.Controls.Chrome.TitleBarDecorations.CloseButton);
                }
                else
                {
                    buttons.Should().Be(Avalonia.Controls.Chrome.TitleBarDecorations.All);
                }

                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies a message row shows the avatar of the sender with the unread dot on it, no separator, and that the
    /// selected row is a rounded block outlined in the accent.
    /// </summary>
    [Fact]
    public async Task MainWindow_MessageRows_ShowAvatarAndRoundedSelection()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-row-avatars");

                var rows = window.FindControl<ListBox>("MessageList")!.GetVisualDescendants().OfType<ListBoxItem>().ToList();
                foreach (var row in rows)
                {
                    var item = (MessageItemViewModel)row.DataContext!;
                    var avatar = row.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("avatar"));
                    avatar.Bounds.Size.Should().Be(new Size(32, 32));
                    Color(avatar.Background).Should().Be(Color(item.SenderBrush));
                    ((TextBlock)avatar.Child!).Text.Should().Be(item.SenderInitial);
                    var dot = row.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("unreadDot"));
                    dot.Parent.Should().BeSameAs(avatar.Parent);
                    row.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("messageRow"))
                        .Should().ContainSingle().Which.BorderThickness.Should().Be(default(Thickness));

                    var presenter = row.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>()
                        .First(p => p.Name == "PART_ContentPresenter");
                    presenter.CornerRadius.Should().Be(new CornerRadius(8));
                    presenter.BorderThickness.Should().Be(new Thickness(1));
                    Color(presenter.BorderBrush).Should().Be(
                        row.IsSelected ? Token(window, "Brush.Accent") : Avalonia.Media.Colors.Transparent);
                }

                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies times and unread counts use the fixed width font, and the selected folder is a rounded block.
    /// </summary>
    [Fact]
    public async Task MainWindow_TimesAndCounts_UseTheMonoFont()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-mono");

                var time = window.FindControl<ListBox>("MessageList")!.GetVisualDescendants().OfType<TextBlock>()
                    .First(t => t.Text == scenario.ViewModel.Messages[0].ListTimeText);
                time.FontFamily.FamilyNames.Should().Contain("Cascadia Mono").And.Contain("Consolas");
                VisibleBadges(window).Should().NotBeEmpty()
                    .And.OnlyContain(b => b.FontFamily.FamilyNames.Contains("Cascadia Mono"));
                var selected = window.GetVisualDescendants().OfType<TreeViewItem>().Single(i => i.IsSelected);
                selected.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PART_LayoutRoot")
                    .CornerRadius.Should().Be(new CornerRadius(8));
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the message actions sit in a rounded tool bar in which only replying is written out.
    /// </summary>
    [Fact]
    public async Task MainWindow_ReaderActions_FormAToolBarOfIcons()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario(withAi: true);
                scenario.Localizer.SetPreference("en");
                scenario.ColorMode.IsHtmlMailDark = true;
                scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<p>rich</p>");
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel, Width = 1900, Height = 900 };
                Render(window, "main-window-tool-bar", "en");
                UiQueries.ExpandReaderActions(window);

                var bar = UiQueries.ReaderActions(window)!;
                bar.CornerRadius.Should().Be(new CornerRadius(12));
                bar.BorderThickness.Should().Be(new Thickness(1));
                var buttons = bar.GetVisualDescendants().OfType<Button>().ToList();
                buttons.Where(b => b.GetVisualDescendants().OfType<TextBlock>().Any())
                    .Select(UiQueries.Caption).Should().Equal("Reply");
                bar.Parent.Should().NotBeNull();
                bar.GetVisualAncestors().OfType<MessageView>().Should().ContainSingle("the bar sits in the message header");
                buttons.Should().OnlyContain(b => !string.IsNullOrEmpty(ToolTip.GetTip(b) as string)
                    && !string.IsNullOrEmpty(UiQueries.Caption(b)));
                // A hidden button is not templated, so only the shown ones have an icon.
                buttons.Where(b => b.IsEffectivelyVisible)
                    .Should().OnlyContain(b => b.GetVisualDescendants().OfType<PathIcon>().Any(i => i.Data != null));
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the expanded bar shows every action inline in a wide and in a narrow header.
    /// </summary>
    /// <param name="width">The window width.</param>
    [Theory]
    [InlineData(1900)]
    [InlineData(1000)]
    public async Task MainWindow_ReaderActions_ShowEveryActionAtAnyWidth(int width)
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel, Width = width, Height = 900 };
                Render(window, $"main-window-actions-{width}", "en");
                UiQueries.ExpandReaderActions(window);

                var bar = UiQueries.ReaderActions(window)!;
                var visible = bar.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)
                    .Select(UiQueries.Caption).ToList();
                visible.Should().Contain(["Reply", "Forward", "Star", "Delete"]);
                visible.Should().Contain(["Labels", "Archive", "View in browser"]);
                // A bar at the top right of a wide header puts its last button where the handle was, so that one must be harmless.
                visible[^1].Should().Be("View in browser");

                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the bar hides only the caption of Reply in a narrow header: the texts of its tooltips and of the labels
    /// menu, which are logically inside the bar, stay visible at every width.
    /// </summary>
    /// <param name="width">The window width.</param>
    /// <param name="caption">Whether Reply is expected to show its caption.</param>
    [Theory]
    [InlineData(800, false)]
    [InlineData(1900, true)]
    public async Task MainWindow_ReaderActions_HideOnlyTheReplyCaption(int width, bool caption)
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel, Width = width, Height = 900 };
                Render(window, $"main-window-actions-texts-{width}", "en");
                UiQueries.ExpandReaderActions(window);
                var buttons = UiQueries.ReaderActions(window)!.GetVisualDescendants().OfType<Button>().ToList();
                var reply = buttons.Single(b => UiQueries.Caption(b) == "Reply");
                var forward = buttons.Single(b => UiQueries.Caption(b) == "Forward");
                var labels = buttons.Single(b => UiQueries.Caption(b) == "Labels");

                reply.GetVisualDescendants().OfType<TextBlock>().Single().IsVisible.Should().Be(caption);

                ToolTip.SetIsOpen(forward, true);
                Dispatcher.UIThread.RunJobs();
                var tip = window.GetVisualDescendants().OfType<ToolTip>().Single();
                tip.GetVisualDescendants().OfType<TextBlock>().Should().ContainSingle()
                    .Which.IsVisible.Should().BeTrue();
                ToolTip.SetIsOpen(forward, false);

                var flyout = labels.Flyout.Should().BeOfType<Flyout>().Subject;
                flyout.ShowAt(labels);
                Dispatcher.UIThread.RunJobs();
                var texts = ((Control)flyout.Content!).GetVisualDescendants().OfType<TextBlock>().ToList();
                texts.Select(t => t.Text).Should().Contain("Work");
                texts.Should().OnlyContain(t => t.IsVisible);
                flyout.Hide();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the bar in a wide header is compact and starts at the top edge of the avatar instead of floating in the middle.
    /// </summary>
    [Fact]
    public async Task MainWindow_ReaderActions_AreCompactAndTopAligned()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel, Width = 1900, Height = 900 };
                Render(window, "main-window-actions-compact", "en");
                UiQueries.ExpandReaderActions(window);

                var bar = UiQueries.ReaderActions(window)!;
                var avatar = window.GetVisualDescendants().OfType<Border>()
                    .First(b => b.Width == 40 && b.Height == 40 && b.CornerRadius == new CornerRadius(20));
                var barTop = bar.TranslatePoint(default, window)!.Value.Y;
                var avatarTop = avatar.TranslatePoint(default, window)!.Value.Y;
                barTop.Should().BeApproximately(avatarTop, 2);
                bar.Bounds.Height.Should().BeLessThanOrEqualTo(40);
                bar.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)
                    .Should().OnlyContain(b => b.Bounds.Height <= 32);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the bar shows only a handle at rest, expands while the pointer rests on it and folds again after the
    /// pointer left.
    /// </summary>
    [Fact]
    public async Task MainWindow_ReaderActions_ExpandOnHoverAndFoldAfterwards()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel, Width = 1900, Height = 900 };
                Render(window, "main-window-actions-hover", "en");

                var bar = UiQueries.ReaderActions(window)!;
                HoverExpand.SetDelay(bar, TimeSpan.FromMilliseconds(30));
                var handle = bar.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Handle");
                var reply = bar.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => UiQueries.Caption(b) == "Reply");
                handle.IsEffectivelyVisible.Should().BeTrue();
                (reply?.IsEffectivelyVisible ?? false).Should().BeFalse();
                bar.Classes.Should().NotContain(HoverExpand.ExpandedClass);

                var inside = handle.TranslatePoint(new Point(10, 10), window)!.Value;
                window.MouseMove(inside);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                bar.Classes.Should().Contain(HoverExpand.ExpandedClass);
                handle.IsEffectivelyVisible.Should().BeFalse();
                bar.GetVisualDescendants().OfType<Button>().Single(b => UiQueries.Caption(b) == "Reply")
                    .IsEffectivelyVisible.Should().BeTrue();

                window.MouseMove(new Point(5, 5));
                await Task.Delay(150, TestContext.Current.CancellationToken);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                bar.Classes.Should().NotContain(HoverExpand.ExpandedClass);
                handle.IsEffectivelyVisible.Should().BeTrue();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the bar stays expanded under the labels menu already at its first expansion, when the button of that menu
    /// is only created by expanding.
    /// </summary>
    [Fact]
    public async Task MainWindow_ReaderActions_FirstExpansion_StaysOpenUnderTheLabelsMenu()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel, Width = 1200, Height = 760 };
                Render(window, "main-window-actions-menu", "en");
                var bar = UiQueries.ReaderActions(window)!;
                HoverExpand.SetDelay(bar, TimeSpan.FromMilliseconds(30));
                var handle = bar.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Handle");

                window.MouseMove(handle.TranslatePoint(new Point(10, 10), window)!.Value);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var labels = bar.GetVisualDescendants().OfType<Button>().Single(b => UiQueries.Caption(b) == "Labels");
                var point = labels.TranslatePoint(new Point(labels.Bounds.Width / 2, labels.Bounds.Height / 2), window)!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                labels.Flyout!.IsOpen.Should().BeTrue();

                window.MouseMove(new Point(5, 5));
                await Task.Delay(150, TestContext.Current.CancellationToken);
                Dispatcher.UIThread.RunJobs();

                bar.Classes.Should().Contain(HoverExpand.ExpandedClass);
                labels.Flyout.Hide();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the bar floats over the header, so expanding it does not change the height of the header.
    /// </summary>
    [Fact]
    public async Task MainWindow_ReaderActions_DoNotChangeTheHeaderHeightWhenExpanding()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                foreach (var width in (int[])[1900, 800])
                {
                    var window = new MainWindow { DataContext = scenario.ViewModel, Width = width, Height = 900 };
                    Render(window, $"main-window-actions-stable-{width}", "en");
                    var view = window.GetVisualDescendants().OfType<MessageView>().Single();
                    var before = view.Bounds.Height;
                    var heights = window.GetVisualDescendants().OfType<Border>().Where(b => b.Name == "ReaderActions")
                        .Select(b => b.Bounds.Height).ToList();

                    UiQueries.ExpandReaderActions(window);
                    Snapshot(window, $"main-window-actions-stable-{width}-expanded");

                    window.GetVisualDescendants().OfType<MessageView>().Single().Bounds.Height.Should().Be(before);
                    UiQueries.ReaderActions(window)!.Bounds.Height.Should().Be(heights.Single());
                    window.Close();
                }
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the labels of a message are shown in its header, and that a message without labels leaves no gap there.
    /// </summary>
    [Fact]
    public async Task MessageView_Labels_ShownInHeaderWithoutGapWhenNone()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                scenario.Messages[0].AddLabel(scenario.Work);
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel, Width = 1900, Height = 900 };
                Render(window, "main-window-header-labels", "en");

                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages.Single(m => m.Id == scenario.Messages[0].Id);
                await scenario.ViewModel.WhenIdleAsync();
                Dispatcher.UIThread.RunJobs();
                var chips = window.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.Name == "LabelChips");
                chips.IsEffectivelyVisible.Should().BeTrue();
                chips.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).Should().Contain(scenario.Work.Name);
                Snapshot(window, "main-window-header-labels-shown");

                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages.First(m => m.Id != scenario.Messages[0].Id);
                await scenario.ViewModel.WhenIdleAsync();
                Dispatcher.UIThread.RunJobs();
                chips = window.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.Name == "LabelChips");
                chips.IsEffectivelyVisible.Should().BeFalse();

                // The hidden row adds nothing below the time line, so the body does not move for unlabelled mail.
                var info = window.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "HeaderInfo");
                var timeBottom = info.Children.OfType<Control>().Where(c => Grid.GetRow(c) == 2).Max(c => c.Bounds.Bottom);
                (info.Bounds.Height - timeBottom).Should().BeLessThan(1);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the HTML body sits in a rounded white frame that keeps the native web view away from its corners.
    /// </summary>
    [Fact]
    public async Task MessageView_HtmlBody_SitsInAWhiteFrame()
    {
        await DispatchAsync(
            () =>
            {
                var view = new MessageView();
                var window = new Window { Content = view };
                window.Show();
                Dispatcher.UIThread.RunJobs();

                var body = view.GetLogicalDescendants().OfType<Swiftlet.Desktop.Controls.HtmlBodyView>().Single();
                var frame = body.Parent.Should().BeOfType<Border>().Subject;
                frame.CornerRadius.Should().Be(new CornerRadius(8));
                frame.Padding.Should().Be(new Thickness(8));
                frame.BorderThickness.Should().Be(new Thickness(1));
                Color(frame.Background).Should().Be(Avalonia.Media.Colors.White);
                window.Close();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the selected settings page is a rounded block like the selected folder, without a bar at its side.
    /// </summary>
    [Fact]
    public async Task SettingsWindow_SelectedPage_IsARoundedBlockWithoutBar()
    {
        await DispatchAsync(
            () =>
            {
                var window = new SettingsWindow
                {
                    DataContext = new SettingsViewModel(new FakeAppSettings(), TestLocalizer.English(), new FakeRemoteImageRules()),
                };
                Render(window, "settings-selected-page");

                var item = window.GetVisualDescendants().OfType<TabItem>().Single(i => i.IsSelected);
                var layout = item.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_LayoutRoot");
                layout.CornerRadius.Should().Be(new CornerRadius(8));
                Color(layout.Background).Should().Be(Token(window, "Brush.AccentSubtle"));
                var bar = item.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_SelectedPipe");
                Color(bar.Background).A.Should().Be(0);
                window.Close();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the selected contact is outlined in the accent like the selected message.
    /// </summary>
    [Fact]
    public async Task ContactsWindow_SelectedContact_IsOutlinedInTheAccent()
    {
        await DispatchAsync(
            async () =>
            {
                var viewModel = await CreateContactsAsync(TestLocalizer.English());
                viewModel.SelectedContact = viewModel.Contacts[0];
                var window = new ContactsWindow { DataContext = viewModel };
                Render(window, "contacts-selected-row");

                var rows = window.GetVisualDescendants().OfType<ListBoxItem>().ToList();
                rows.Should().Contain(r => r.IsSelected);
                foreach (var row in rows)
                {
                    var border = row.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("row"));
                    border.CornerRadius.Should().Be(new CornerRadius(8));
                    border.BorderThickness.Should().Be(new Thickness(1));
                    Color(border.BorderBrush).Should().Be(
                        row.IsSelected ? Token(window, "Brush.Accent") : Avalonia.Media.Colors.Transparent);
                }

                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the message window shows its actions in the same tool bar as the reading pane, and the message in a panel.
    /// </summary>
    [Fact]
    public async Task MessageWindow_Actions_FormTheSameToolBar()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                scenario.ColorMode.IsHtmlMailDark = true;
                scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<p>rich</p>");
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                scenario.ViewModel.OpenMessageWindow(scenario.ViewModel.Messages[0]);
                var window = new MessageWindow { DataContext = scenario.Dialogs.MessageWindows.Single() };
                Render(window, "message-window-tool-bar", "en");

                var bar = UiQueries.ReaderActions(window)!;
                bar.Classes.Should().Contain("toolbar");
                bar.CornerRadius.Should().Be(new CornerRadius(12));
                bar.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Handle").IsEffectivelyVisible.Should().BeTrue();
                bar.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "ActionContent").IsVisible.Should().BeFalse();
                UiQueries.ExpandReaderActions(window);
                // The AI buttons exist but stay hidden while AI is not set up.
                var buttons = bar.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
                buttons.Should().HaveCount(6).And.OnlyContain(b => !string.IsNullOrEmpty(ToolTip.GetTip(b) as string))
                    .And.OnlyContain(b => b.Classes.Contains("compact"));
                buttons.Where(b => b.GetVisualDescendants().OfType<TextBlock>().Any())
                    .Select(UiQueries.Caption).Should().Equal("Reply");
                var panel = window.FindControl<Border>("MessagePanel")!;
                panel.Classes.Should().Contain("pane");
                panel.CornerRadius.Should().Be(new CornerRadius(12));
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the message window offers summary and translation when AI is ready and shows the answer in its own panel.
    /// </summary>
    [Fact]
    public async Task MessageWindow_AiReady_ShowsSummaryInPanel()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario(withAi: true);
                scenario.Localizer.SetPreference("en");
                scenario.Dispatcher.OnStream<Swiftlet.Application.Ai.SummarizeMessageQuery, Swiftlet.Application.Ai.AiOutput>(
                    (_, token) => AiAssistViewModelTests.Parts(
                        [new Swiftlet.Application.Ai.AiOutput(Swiftlet.Application.Ai.AiOutputKind.Text, "A short summary")], token));
                await scenario.StartAsync();
                scenario.ViewModel.OpenMessageWindow(scenario.ViewModel.Messages[0]);
                var viewModel = scenario.Dialogs.MessageWindows.Single();
                var window = new MessageWindow { DataContext = viewModel };
                Render(window, "message-window-ai", "en");
                UiQueries.ExpandReaderActions(window);

                var buttons = UiQueries.ReaderActions(window)!.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
                buttons.Should().HaveCount(8);
                var summarize = buttons.Single(b => ToolTip.GetTip(b) as string == "Summarize");
                buttons.Should().Contain(b => ToolTip.GetTip(b) as string == "Translate");

                summarize.Command!.Execute(null);
                await viewModel.AiAssist!.Running;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                var aiPanel = window.GetVisualDescendants().OfType<AiPanel>().Single();
                aiPanel.IsVisible.Should().BeTrue();
                window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "AiResultText").Text
                    .Should().Be("A short summary");
                scenario.ViewModel.AiAssist!.IsOpen.Should().BeFalse();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies a narrow message window still shows every action inline once the bar is expanded.
    /// </summary>
    [Fact]
    public async Task MessageWindow_Narrow_ShowsEveryActionInline()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario(withAi: true);
                scenario.Localizer.SetPreference("en");
                await scenario.StartAsync();
                scenario.ViewModel.OpenMessageWindow(scenario.ViewModel.Messages[0]);
                var viewModel = scenario.Dialogs.MessageWindows.Single();
                var window = new MessageWindow { DataContext = viewModel, WindowState = WindowState.Normal, Width = 520, Height = 600 };
                Render(window, "message-window-narrow", "en");
                UiQueries.ExpandReaderActions(window);

                var buttons = UiQueries.ReaderActions(window)!.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.IsEffectivelyVisible).ToList();
                buttons.Should().HaveCount(8);
                buttons.Should().Contain(b => b.Command == viewModel.ArchiveCommand);
                // A bar at the top right of a wide header puts its last button where the handle was, so that one must be harmless.
                buttons[^1].Name.Should().Be("ColorToggle");
                foreach (var button in buttons)
                {
                    button.TranslatePoint(default, window)!.Value.X.Should().BeGreaterThanOrEqualTo(0, UiQueries.Caption(button));
                    button.TranslatePoint(new Point(button.Bounds.Width, 0), window)!.Value.X
                        .Should().BeLessThanOrEqualTo(520, UiQueries.Caption(button));
                }

                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies a dark theme paints the frame and the web view dark and offers the original colors in the reading pane.
    /// </summary>
    [Fact]
    public async Task MainWindow_DarkTheme_ShowsDarkBodyWithColorToggle()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                scenario.ColorMode.IsHtmlMailDark = true;
                scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<p>rich</p>");
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel, Width = 1900, Height = 900 };
                Render(window, "main-window-html-dark", "en");
                UiQueries.ExpandReaderActions(window);
                var htmlView = window.GetVisualDescendants().OfType<Swiftlet.Desktop.Controls.HtmlBodyView>().Single();
                var frame = htmlView.Parent.Should().BeOfType<Border>().Subject;
                var toggle = UiQueries.ReaderActions(window)!.GetVisualDescendants().OfType<Button>()
                    .Single(b => b.Name == "ColorToggle");
                var dark = Avalonia.Media.Color.Parse(Swiftlet.Desktop.Html.HtmlMailDocument.DarkPageColor);

                htmlView.IsDark.Should().BeTrue();
                Color(frame.Background).Should().Be(dark);
                Color(htmlView.Child.Should().BeOfType<NativeWebView>().Subject.Background).Should().Be(dark);
                toggle.IsVisible.Should().BeTrue();
                toggle.IsEffectivelyEnabled.Should().BeTrue();
                ToolTip.GetTip(toggle).Should().Be("Show original colors");

                toggle.Command!.Execute(null);
                Dispatcher.UIThread.RunJobs();

                Color(frame.Background).Should().Be(Avalonia.Media.Colors.White);
                Color(((NativeWebView)htmlView.Child!).Background).Should().Be(Avalonia.Media.Colors.White);
                toggle.IsVisible.Should().BeTrue();
                ToolTip.GetTip(toggle).Should().Be("Show in dark colors");

                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[1];
                await scenario.ViewModel.WhenIdleAsync();
                Dispatcher.UIThread.RunJobs();

                toggle.IsVisible.Should().BeTrue();
                toggle.IsEffectivelyEnabled.Should().BeFalse("a plain text message already follows the theme");
                Snapshot(window, "main-window-text-dark");
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the message window always shows the color button, usable only for an HTML body in a dark theme.
    /// </summary>
    /// <param name="dark">Whether the app theme is dark.</param>
    /// <param name="html">Whether the message has an HTML body.</param>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task MessageWindow_ColorToggle_AlwaysShownAndEnabledForDarkHtml(bool dark, bool html)
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.ColorMode.IsHtmlMailDark = dark;
                scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: html ? "<p>rich</p>" : null);
                await scenario.StartAsync();
                scenario.ViewModel.OpenMessageWindow(scenario.ViewModel.Messages[0]);
                var window = new MessageWindow { DataContext = scenario.Dialogs.MessageWindows.Single() };
                Render(window, $"message-window-color-toggle-{dark}-{html}");

                UiQueries.ExpandReaderActions(window);
                var toggle = UiQueries.ReaderActions(window)!.GetVisualDescendants().OfType<Button>()
                    .Single(b => b.Name == "ColorToggle");
                toggle.IsVisible.Should().BeTrue();
                toggle.IsEffectivelyEnabled.Should().Be(dark && html);
                toggle.GetVisualDescendants().OfType<PathIcon>().Count(i => i.IsEffectivelyVisible).Should().Be(1);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the color mode source follows the theme the application is actually drawn in and reports changes.
    /// </summary>
    [Fact]
    public async Task AvaloniaColorModeSource_ThemeSwitched_ReportsTheNewMode()
    {
        await DispatchAsync(
            () =>
            {
                var application = Avalonia.Application.Current!;
                var previous = application.RequestedThemeVariant;
                try
                {
                    application.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
                    var source = new Swiftlet.Desktop.Services.AvaloniaColorModeSource();
                    var seen = new List<bool>();
                    source.Changed += (_, _) => seen.Add(source.IsHtmlMailDark);
                    source.IsHtmlMailDark.Should().BeFalse();

                    application.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
                    application.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;

                    seen.Should().Equal(true, false);
                }
                finally
                {
                    application.RequestedThemeVariant = previous;
                }

                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies a dark theme is not reported while mail is set not to follow it, and that changing the setting is announced.
    /// </summary>
    [Fact]
    public async Task AvaloniaColorModeSource_MailNotFollowingTheme_ReportsLight()
    {
        await DispatchAsync(
            () =>
            {
                var application = Avalonia.Application.Current!;
                var previous = application.RequestedThemeVariant;
                try
                {
                    application.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
                    var settings = new FakeAppSettings();
                    var source = new Swiftlet.Desktop.Services.AvaloniaColorModeSource(settings);
                    var seen = new List<bool>();
                    source.Changed += (_, _) => seen.Add(source.IsHtmlMailDark);
                    source.IsHtmlMailDark.Should().BeTrue();

                    settings.SetMailFollowsTheme(false);
                    settings.SetMailFollowsTheme(true);

                    seen.Should().Equal(false, true);
                }
                finally
                {
                    application.RequestedThemeVariant = previous;
                }

                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the setting reaches listed messages through the real color source: in a dark theme, switching mail off
    /// from following it shows the original colors and disables the color button, and switching it on brings them back.
    /// </summary>
    [Fact]
    public async Task MainWindowViewModel_MailFollowsThemeSwitched_ListedMessagesFollow()
    {
        await DispatchAsync(
            async () =>
            {
                var application = Avalonia.Application.Current!;
                var previous = application.RequestedThemeVariant;
                try
                {
                    application.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
                    var settings = new FakeAppSettings();
                    var source = new Swiftlet.Desktop.Services.AvaloniaColorModeSource(settings);
                    var scenario = new MainWindowViewModelTests.Scenario(colorModeSource: source);
                    scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<p>rich</p>");
                    await scenario.StartAsync();
                    var item = scenario.ViewModel.Messages[0];
                    item.IsDarkBody.Should().BeTrue();
                    item.ToggleColorsCommand.CanExecute(null).Should().BeTrue();

                    settings.SetMailFollowsTheme(false);

                    item.IsDarkBody.Should().BeFalse();
                    item.HtmlDocument.Should().Be(Swiftlet.Desktop.Html.HtmlMailDocument.Build("<p>rich</p>"));
                    item.ToggleColorsCommand.CanExecute(null).Should().BeFalse();

                    settings.SetMailFollowsTheme(true);

                    item.IsDarkBody.Should().BeTrue();
                    item.ToggleColorsCommand.CanExecute(null).Should().BeTrue();
                }
                finally
                {
                    application.RequestedThemeVariant = previous;
                }
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the message actions keep their size and every button its place, whatever the theme and the message.
    /// </summary>
    [Fact]
    public async Task MainWindow_ReaderActions_StayInPlaceAcrossThemesAndMessages()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<p>rich</p>");
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                window.Show();
                var layouts = new List<string>();

                foreach (var dark in (bool[])[false, true])
                {
                    scenario.ColorMode.IsHtmlMailDark = dark;
                    foreach (var message in scenario.ViewModel.Messages)
                    {
                        scenario.ViewModel.SelectedMessage = message;
                        await scenario.ViewModel.WhenIdleAsync();
                        Dispatcher.UIThread.RunJobs();
                        window.UpdateLayout();
                        var bar = UiQueries.ReaderActions(window)!;
                        var places = bar.GetVisualDescendants().OfType<Button>()
                            .Select(b => $"{b.TranslatePoint(default, window)}{b.Bounds.Size}");
                        layouts.Add($"{bar.Bounds}|{string.Join(';', places)}");
                    }
                }

                layouts.Should().HaveCount(4);
                layouts.Distinct().Should().ContainSingle();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the counts of the account page use the fixed width font.
    /// </summary>
    [Fact]
    public async Task MainWindow_AccountPageCounts_UseTheMonoFont()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-account-counts");
                scenario.ViewModel.SelectedNode = scenario.ViewModel.Accounts[0];
                await scenario.ViewModel.WhenIdleAsync();
                Dispatcher.UIThread.RunJobs();

                var card = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "StatisticsCard");
                var counts = card.GetVisualDescendants().OfType<TextBlock>()
                    .Where(t => int.TryParse(t.Text, out _))
                    .ToList();
                counts.Should().HaveCountGreaterThanOrEqualTo(5)
                    .And.OnlyContain(t => t.FontFamily.FamilyNames.Contains("Cascadia Mono"));
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the day fields of the search cannot be typed into: a click opens the calendar, which offers only days
    /// that make a range, and a button removes a chosen day.
    /// </summary>
    [Fact]
    public async Task MainWindow_SearchDays_ComeFromTheCalendarOnly()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                await scenario.StartAsync();
                var filter = scenario.ViewModel.Filter;
                filter.IsExpanded = true;
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-search-days", "en");

                var panel = window.FindControl<Control>("SearchFilters")!;
                var pickers = panel.GetVisualDescendants().OfType<CalendarDatePicker>().ToList();
                var boxes = pickers.Select(p => p.GetVisualDescendants().OfType<TextBox>().Single()).ToList();
                boxes.Should().OnlyContain(b => b.IsReadOnly);
                // A date pattern would invite typing.
                pickers.Should().OnlyContain(p => p.PlaceholderText == "Select a date");
                var clear = panel.GetVisualDescendants().OfType<Button>()
                    .Where(b => UiQueries.Caption(b) == "Clear date")
                    .ToList();
                clear.Should().HaveCount(2).And.OnlyContain(b => !b.IsEffectivelyVisible);

                var point = boxes[0].TranslatePoint(new Point(20, boxes[0].Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                pickers[0].IsDropDownOpen.Should().BeTrue();
                pickers[0].IsDropDownOpen = false;

                // The day of the clock of the scenario, not of this machine.
                var today = filter.Today.ToDateTime(TimeOnly.MinValue);
                pickers.Select(p => p.DisplayDateEnd).Should().Equal(today, today);
                pickers[0].SelectedDate = today.AddDays(-5);
                pickers[1].SelectedDate = today.AddDays(-2);
                Dispatcher.UIThread.RunJobs();

                pickers[0].DisplayDateEnd.Should().Be(today.AddDays(-2));
                pickers[1].DisplayDateStart.Should().Be(today.AddDays(-5));
                clear.Should().OnlyContain(b => b.IsEffectivelyVisible && ToolTip.GetTip(b) as string == "Clear date");

                clear[0].Command!.Execute(null);
                Dispatcher.UIThread.RunJobs();

                filter.DateFrom.Should().BeNull();
                pickers[0].SelectedDate.Should().BeNull();
                boxes[0].Text.Should().BeNullOrEmpty();
                pickers[1].DisplayDateStart.Should().BeNull();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the search conditions can be hidden where they are, by their button or with Escape, keeping them.
    /// </summary>
    /// <param name="escape">Whether Escape is pressed instead of the button.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MainWindow_SearchConditions_CanBeHiddenFromThePanel(bool escape)
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                await scenario.StartAsync();
                var filter = scenario.ViewModel.Filter;
                filter.IsExpanded = true;
                filter.Subject = "report";
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-search-collapse", "en");

                var panel = window.FindControl<Control>("SearchFilters")!;
                // The card keeps clear of the edges of the list panel it lies in, inside the panel's own 1 wide edge.
                var list = window.FindControl<Control>("MessagePane")!;
                var offset = panel.TranslatePoint(default, list)!.Value;
                offset.Should().Be(new Point(9, 9));
                (list.Bounds.Width - offset.X - panel.Bounds.Width).Should().BeApproximately(9, 0.5);
                panel.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).Should().Contain("Search conditions");
                var button = window.FindControl<Button>("CollapseFiltersButton")!;
                UiQueries.Caption(button).Should().Be("Hide search conditions");
                ToolTip.GetTip(button).Should().Be("Hide search conditions");

                var point = (escape
                    ? (Control)panel.GetVisualDescendants().OfType<TextBox>().First()
                    : button).TranslatePoint(new Point(8, 8), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                if (escape)
                {
                    window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                }

                Dispatcher.UIThread.RunJobs();

                filter.IsExpanded.Should().BeFalse();
                panel.IsVisible.Should().BeFalse();
                filter.Subject.Should().Be("report");
                var toggle = window.FindControl<ToggleButton>("FilterToggle")!;
                toggle.IsChecked.Should().BeFalse();
                toggle.IsFocused.Should().BeTrue();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the message actions only show while a message is open.
    /// </summary>
    [Fact]
    public async Task MainWindow_NothingSelected_HidesReaderActions()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-no-actions");
                UiQueries.ReaderActions(window).Should().BeNull();

                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                Snapshot(window, "main-window-actions");

                UiQueries.ReaderActions(window)!.IsEffectivelyVisible.Should().BeTrue();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the three panes and every message action stay inside the narrowest window, even with a very long address.
    /// </summary>
    /// <param name="language">The UI language.</param>
    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    [InlineData("en")]
    public async Task MainWindow_MinimumWidth_PanesAndActionsFit(string language)
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                // With AI and a dark HTML message, the pane has the most actions.
                var scenario = new MainWindowViewModelTests.Scenario(withAi: true);
                scenario.Localizer.SetPreference(language);
                var longAccount = TestData.Account($"{new string('a', 68)}@example.com");
                scenario.Dispatcher.On<Swiftlet.Application.Queries.GetAccountsQuery>(
                    _ => new List<Swiftlet.Domain.Accounts.MailAccount> { scenario.Account, longAccount });
                scenario.ColorMode.IsHtmlMailDark = true;
                scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, "Hello 2", html: "<p>rich</p>");
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();

                var window = new MainWindow { DataContext = scenario.ViewModel, Width = 800, Height = 480 };
                Render(window, $"main-window-narrow-{language}", language);
                UiQueries.ExpandReaderActions(window);

                window.FindControl<Control>("Sidebar")!.Bounds.Width.Should().BeGreaterThanOrEqualTo(180);
                window.FindControl<Control>("MessagePane")!.Bounds.Width.Should().BeGreaterThanOrEqualTo(260);
                var reader = window.FindControl<Control>("ReaderPane")!;
                reader.Bounds.Width.Should().BeGreaterThanOrEqualTo(300);
                reader.Bounds.Right.Should().BeLessThanOrEqualTo(800);
                // Even the narrowest pane shows every action inline, inside the pane.
                var buttons = UiQueries.ReaderActions(window)!.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.IsEffectivelyVisible).ToList();
                buttons.Should().HaveCount(10);
                var bar = UiQueries.ReaderActions(window)!;
                foreach (var button in buttons)
                {
                    button.Bounds.Width.Should().BeGreaterThan(0);
                    button.TranslatePoint(default, bar)!.Value.X.Should().BeGreaterThanOrEqualTo(0, UiQueries.Caption(button));
                    button.TranslatePoint(new Point(button.Bounds.Width, 0), bar)!.Value.X
                        .Should().BeLessThanOrEqualTo(bar.Bounds.Width, UiQueries.Caption(button));
                }

                bar.TranslatePoint(new Point(bar.Bounds.Width, 0), reader)!.Value.X.Should().BeLessThanOrEqualTo(reader.Bounds.Width);

                Snapshot(window, $"main-window-narrow-actions-{language}");
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the main window and the settings picker render in every color scheme and both themes.
    /// </summary>
    /// <param name="scheme">The color scheme.</param>
    /// <param name="dark">Whether the dark theme is used.</param>
    [Theory]
    [InlineData("ocean", false)]
    [InlineData("indigo", false)]
    [InlineData("indigo", true)]
    [InlineData("forest", false)]
    [InlineData("forest", true)]
    [InlineData("sand", false)]
    [InlineData("sand", true)]
    [InlineData("graphite", false)]
    [InlineData("graphite", true)]
    public async Task Windows_ColorScheme_Render(string scheme, bool dark)
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("zh-Hans");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("zh-Hans");
                await scenario.StartAsync();

                // Nothing is awaited from here on, so no other test sees the changed colors.
                var application = Avalonia.Application.Current!;
                var applier = new Swiftlet.Desktop.Services.AvaloniaThemeApplier();
                application.RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
                try
                {
                    applier.ApplyColorScheme(scheme);
                    var suffix = $"{scheme}-{(dark ? "dark" : "light")}";
                    var window = new MainWindow { DataContext = scenario.ViewModel };
                    window.Show();
                    Snapshot(window, $"scheme-main-{suffix}");

                    var settings = new SettingsViewModel(
                        new FakeAppSettings { ColorScheme = scheme }, LocalizationManager.Instance, new FakeRemoteImageRules());
                    var dialog = new SettingsWindow { DataContext = settings };
                    dialog.Show();
                    Dispatcher.UIThread.RunJobs();
                    dialog.GetVisualDescendants().OfType<TabControl>().Single().SelectedIndex = 1;
                    Dispatcher.UIThread.RunJobs();
                    var picker = dialog.GetVisualDescendants().OfType<ComboBox>()
                        .Single(c => c.ItemsSource == settings.ColorSchemeOptions);
                    picker.SelectedItem.Should().BeSameAs(settings.SelectedColorScheme);
                    Snapshot(dialog, $"scheme-settings-{suffix}");

                    settings.Detach();
                    dialog.Close();
                    window.Close();
                }
                finally
                {
                    applier.ApplyColorScheme("ocean");
                    application.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
                }
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies selecting an account replaces the message list and reader with the account page, which fills a wide window
    /// with two columns and fits the narrowest window with one, in both themes.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="sync">The caption of the sync button.</param>
    /// <param name="dark">Whether the dark theme is used.</param>
    [Theory]
    [InlineData("zh-Hans", "立即同步", false)]
    [InlineData("en", "Sync now", false)]
    [InlineData("zh-Hans", "立即同步", true)]
    public async Task MainWindow_AccountSelected_ShowsAccountPage(string language, string sync, bool dark)
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var scenario = new MainWindowViewModelTests.Scenario
                {
                    SyncStatus = new Swiftlet.Application.Sync.AccountSyncStatus(
                        false, DateTimeOffset.UnixEpoch, ["Projects"], DateTimeOffset.UnixEpoch.AddDays(1), "The server is not reachable.", false),
                };
                scenario.Localizer.SetPreference(language);
                await scenario.StartAsync();
                var application = Avalonia.Application.Current!;
                application.RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
                try
                {
                    var window = new MainWindow { DataContext = scenario.ViewModel };
                    Render(window, "main-window-account-before", language);
                    scenario.ViewModel.SelectedNode = scenario.ViewModel.Accounts[0];
                    await scenario.ViewModel.WhenIdleAsync();
                    var suffix = $"{language}-{(dark ? "dark" : "light")}";
                    Snapshot(window, $"main-window-account-{suffix}");

                    window.FindControl<Control>("MessagePane")!.IsVisible.Should().BeFalse();
                    window.FindControl<Control>("ReaderPane")!.IsVisible.Should().BeFalse();
                    var pane = window.FindControl<Control>("AccountPane")!;
                    pane.IsVisible.Should().BeTrue();
                    // The arrows of a scroll bar are buttons too; the page may need one at this height.
                    var captions = pane.GetVisualDescendants().OfType<Button>()
                        .Where(b => b.IsEffectivelyVisible && b.FindAncestorOfType<ScrollBar>() is null)
                        .Select(UiQueries.Caption)
                        .ToList();
                    captions.Should().Contain(sync).And.HaveCount(3, "the password account cannot sign in again in the browser");

                    window.Width = 1920;
                    window.Height = 900;
                    Snapshot(window, $"main-window-account-wide-{suffix}");
                    var page = pane.GetVisualDescendants().OfType<Swiftlet.Desktop.Views.AccountPage>().Single();
                    var content = page.FindControl<Control>("PageContent")!;
                    var actions = page.FindControl<Control>("HeaderActions")!;
                    var statistics = page.FindControl<Control>("StatisticsCard")!;
                    var settings = page.FindControl<Control>("SettingsColumn")!;
                    content.Bounds.Width.Should().BeApproximately(
                        page.Bounds.Width - content.Margin.Left - content.Margin.Right, 2, "the page fills the pane");
                    settings.Bounds.Top.Should().Be(statistics.Bounds.Top, "a wide page has two columns");
                    settings.Bounds.Left.Should().BeGreaterThan(statistics.Bounds.Right);
                    settings.Bounds.Right.Should().BeApproximately(content.Bounds.Width, 2);
                    Grid.GetRow(actions).Should().Be(0, "the buttons stand beside the name");

                    window.Width = 800;
                    window.Height = 480;
                    Snapshot(window, $"main-window-account-narrow-{suffix}");
                    settings.Bounds.Top.Should().BeGreaterThan(statistics.Bounds.Bottom, "a narrow page has one column");
                    statistics.Bounds.Width.Should().BeApproximately(content.Bounds.Width, 2);
                    settings.Bounds.Width.Should().BeApproximately(content.Bounds.Width, 2);
                    Grid.GetRow(actions).Should().Be(1, "the buttons move below the name");
                    foreach (var button in pane.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
                    {
                        button.Bounds.Width.Should().BeGreaterThan(0);
                        button.TranslatePoint(new Point(button.Bounds.Width, 0), window)!.Value.X
                            .Should().BeLessThanOrEqualTo(800, UiQueries.Caption(button));
                    }

                    window.Close();
                }
                finally
                {
                    application.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
                }
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the content below the sync status stays where it is when a sync starts, after a success as after a
    /// failure.
    /// </summary>
    /// <param name="language">The UI language.</param>
    /// <param name="failed">Whether the sync before the running one failed.</param>
    [Theory]
    [InlineData("zh-Hans", false)]
    [InlineData("en", false)]
    [InlineData("zh-Hans", true)]
    [InlineData("en", true)]
    public async Task MainWindow_AccountSyncing_KeepsContentInPlace(string language, bool failed)
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var succeeded = DateTimeOffset.UnixEpoch;
                var idle = new Swiftlet.Application.Sync.AccountSyncStatus(
                    false,
                    succeeded,
                    [],
                    failed ? succeeded.AddDays(1) : null,
                    failed ? "The server is not reachable." : null,
                    false);
                var scenario = new MainWindowViewModelTests.Scenario { SyncStatus = idle };
                scenario.Localizer.SetPreference(language);
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel, Width = 800, Height = 600 };
                Render(window, "main-window-account-sync-before", language);
                scenario.ViewModel.SelectedNode = scenario.ViewModel.Accounts[0];
                await scenario.ViewModel.WhenIdleAsync();
                var suffix = $"{language}-{(failed ? "failed" : "succeeded")}";
                Snapshot(window, $"main-window-account-idle-{suffix}");
                var statistics = window.GetVisualDescendants().OfType<Swiftlet.Desktop.Views.AccountPage>().Single()
                    .FindControl<Control>("StatisticsCard")!;
                var top = statistics.TranslatePoint(default, window)!.Value.Y;
                AssertStatisticsCentered(statistics);

                scenario.SyncStatus = idle with { IsSyncing = true };
                scenario.SyncEvents.RaiseSyncStatus(scenario.Account.Id);
                await scenario.ViewModel.WhenIdleAsync();
                Snapshot(window, $"main-window-account-syncing-{suffix}");

                scenario.ViewModel.AccountPage!.HasLastSuccess.Should().BeTrue();
                statistics.TranslatePoint(default, window)!.Value.Y.Should().Be(top);

                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the search conditions are hidden until the filter button is pressed, stay inside the narrowest window and
    /// are bound to the view model.
    /// </summary>
    /// <param name="language">The UI language.</param>
    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("en")]
    public async Task MainWindow_SearchFilters_ExpandOnDemandAndBind(string language)
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference(language);
                await scenario.StartInInboxAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel, Width = 800, Height = 600 };
                Render(window, $"main-window-search-collapsed-{language}", language);
                var panel = window.FindControl<Control>("SearchFilters")!;
                var toggle = window.FindControl<ToggleButton>("FilterToggle")!;
                panel.IsVisible.Should().BeFalse();

                toggle.IsChecked = true;
                var filter = scenario.ViewModel.Filter;
                filter.Participants = "alice";
                filter.DateFrom = new DateOnly(2026, 3, 2);
                filter.DateTo = new DateOnly(2026, 3, 1);
                Render(window, $"main-window-search-filters-{language}", language);

                panel.IsVisible.Should().BeTrue();
                window.FindControl<Control>("FilterIndicator")!.IsVisible.Should().BeTrue();
                var pickers = panel.GetVisualDescendants().OfType<CalendarDatePicker>().ToList();
                pickers.Select(p => p.SelectedDate).Should().Equal(new DateTime(2026, 3, 2), new DateTime(2026, 3, 1));
                var pane = window.FindControl<Control>("MessagePane")!;
                var inputs = panel.GetVisualDescendants().OfType<Control>()
                    .Where(c => c is TextBox { TemplatedParent: null } or CalendarDatePicker or ComboBox or CheckBox or Button { TemplatedParent: null });
                foreach (var input in inputs)
                {
                    input.TranslatePoint(new Point(input.Bounds.Width, 0), pane)!.Value.X.Should().BeLessThanOrEqualTo(pane.Bounds.Width);
                }

                pickers[1].SelectedDate = new DateTime(2026, 3, 5);
                filter.DateTo.Should().Be(new DateOnly(2026, 3, 5));
                var scope = panel.GetVisualDescendants().OfType<ComboBox>().Single();
                scope.SelectedIndex.Should().Be((int)SearchScope.CurrentAccount);
                scope.SelectedIndex = (int)SearchScope.CurrentFolder;
                filter.ScopeIndex.Should().Be((int)SearchScope.CurrentFolder);

                toggle.IsChecked = false;
                Render(window, $"main-window-search-hidden-{language}", language);
                panel.IsVisible.Should().BeFalse();
                filter.Participants.Should().Be("alice");
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies every button showing only an icon says what it does, both in a tooltip and to assistive technology.
    /// </summary>
    [Fact]
    public async Task MainWindow_IconButtons_HaveNameAndToolTip()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-icon-buttons");

                var iconButtons = window.GetVisualDescendants().OfType<Button>().Where(b => b.Content is PathIcon).ToList();

                iconButtons.Should().HaveCountGreaterThanOrEqualTo(6);
                iconButtons.Should().OnlyContain(b =>
                    !string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(b))
                    && !string.IsNullOrEmpty(ToolTip.GetTip(b) as string));
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the selected folder is marked with the subtle accent and a disabled icon button gets no grey box.
    /// </summary>
    [Fact]
    public async Task MainWindow_SelectionAndDisabledButtons_UseTheDesignColors()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel, Width = 1900, Height = 900 };
                Render(window, "main-window-selection-colors");
                UiQueries.ExpandReaderActions(window);

                var row = window.GetVisualDescendants().OfType<TreeViewItem>().Single(i => i.IsSelected);
                var layout = row.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PART_LayoutRoot");
                Color(layout.Background).Should().Be(Token(window, "Brush.AccentSubtle"));
                var disabled = UiQueries.ReaderActions(window)!.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.IsEffectivelyVisible && !b.IsEffectivelyEnabled)
                    .ToList();
                disabled.Should().NotBeEmpty();
                foreach (var button in disabled)
                {
                    var presenter = button.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().First();
                    Color(presenter.Background).A.Should().Be(0);
                }

                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies a row shows the unread dot only while unread, the short time, and label chips tinted with the label color.
    /// </summary>
    [Fact]
    public async Task MainWindow_MessageRow_ShowsUnreadDotListTimeAndChips()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Messages[0].AddLabel(scenario.Work);
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-rows");

                var rows = window.GetVisualDescendants().OfType<ListBoxItem>().ToList();
                rows.Should().HaveCount(2);
                for (var i = 0; i < rows.Count; i++)
                {
                    var item = scenario.ViewModel.Messages[i];
                    var dot = rows[i].GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("unreadDot"));
                    dot.IsEffectivelyVisible.Should().Be(item.IsUnread);
                    rows[i].GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).Should().Contain(item.ListTimeText);
                }

                scenario.ViewModel.Messages.Select(m => m.IsUnread).Should().Contain(true).And.Contain(false);
                var chip = window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("chip"));
                Color(chip.Background).Should().Be(Avalonia.Media.Color.Parse("#26E53935"));
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies rows of the unified inbox name their account inside the row, also for a long address in the narrowest
    /// window, and the rows of a folder do not.
    /// </summary>
    /// <param name="dark">Whether the dark theme is used.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MainWindow_UnifiedInboxWithTwoAccounts_MarksRows(bool dark)
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                var second = TestData.Account($"{new string('a', 48)}@work.example.com");
                var inbox = TestData.Folder(second, "INBOX", Swiftlet.Domain.Folders.FolderRole.Inbox);
                scenario.Messages.Add(TestData.Message(second, inbox, 3, "Hello 3"));
                scenario.Dispatcher.On<Swiftlet.Application.Queries.GetAccountsQuery>(
                    _ => new List<Swiftlet.Domain.Accounts.MailAccount> { scenario.Account, second });
                await scenario.StartAsync();
                var application = Avalonia.Application.Current!;
                application.RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
                try
                {
                    var window = new MainWindow { DataContext = scenario.ViewModel, Width = 800, Height = 480 };
                    Render(window, $"main-window-account-marks-{(dark ? "dark" : "light")}");

                    var rows = window.GetVisualDescendants().OfType<ListBoxItem>().ToList();
                    rows.Should().HaveCount(3);
                    foreach (var row in rows)
                    {
                        var item = (MessageItemViewModel)row.DataContext!;
                        var mark = row.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "AccountTag");
                        mark.IsEffectivelyVisible.Should().BeTrue();
                        mark.GetVisualDescendants().OfType<TextBlock>().Single().Text.Should().Be(item.AccountTag!.Name);
                        mark.TranslatePoint(new Point(mark.Bounds.Width, 0), row)!.Value.X.Should().BeLessThanOrEqualTo(row.Bounds.Width);
                    }

                    scenario.ViewModel.SelectedNode = scenario.ViewModel.Accounts[0].Folders
                        .Single(f => f.Folder.Id == scenario.Inbox.Id);
                    await scenario.ViewModel.WhenIdleAsync();
                    Dispatcher.UIThread.RunJobs();

                    window.GetVisualDescendants().OfType<Grid>().Where(g => g.Name == "AccountTag")
                        .Should().NotBeEmpty().And.OnlyContain(g => !g.IsEffectivelyVisible);
                    window.Close();
                }
                finally
                {
                    application.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
                }
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the selected row has the subtle accent background and an accent outline, and the list has no grey fill.
    /// </summary>
    [Fact]
    public async Task MainWindow_SelectedMessageRow_UsesSubtleAccentAndOutline()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-selected-row");

                var list = window.GetVisualDescendants().OfType<ListBox>().Single();
                Color(list.Background).A.Should().Be(0);
                var row = list.GetVisualDescendants().OfType<ListBoxItem>().Single(i => i.IsSelected);
                var presenter = row.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>()
                    .First(c => c.Name == "PART_ContentPresenter");
                Color(presenter.Background).Should().Be(Token(window, "Brush.AccentSubtle"));
                Color(presenter.BorderBrush).Should().Be(Token(window, "Brush.Accent"));
                presenter.BorderThickness.Should().Be(new Thickness(1));
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies a window without accounts shows the notice with a button that adds one.
    /// </summary>
    [Fact]
    public async Task MainWindow_NoAccounts_ShowsAddAccountNotice()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario(hasAccount: false);
                scenario.Localizer.SetPreference("en");
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-no-accounts", "en");

                var pane = window.FindControl<Control>("MessagePane")!;
                pane.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text)
                    .Should().Contain("Add a mail account to get started").And.NotContain("No messages here");
                var button = pane.GetVisualDescendants().OfType<Button>()
                    .Single(b => b.IsEffectivelyVisible && UiQueries.Caption(b) == "Add account");
                button.Command.Should().BeSameAs(scenario.ViewModel.AddAccountCommand);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies a very long subject and attachment name stay inside the reading pane of the narrowest window, and the
    /// sender avatar shows.
    /// </summary>
    [Fact]
    public async Task MainWindow_LongTextsAt800_StayInsideReader()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Messages[1] = TestData.Message(scenario.Account, scenario.Inbox, 2, new string('W', 160));
                scenario.Messages[1].AddAttachment($"{new string('f', 120)}.pdf", "application/pdf", 10);
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel, Width = 800, Height = 480 };
                Render(window, "main-window-long-texts");

                var reader = window.FindControl<Control>("ReaderPane")!;
                var visible = reader.GetVisualDescendants().OfType<Control>()
                    .Where(c => c is TextBlock or Button && c.IsEffectivelyVisible).ToList();
                visible.OfType<TextBlock>().Select(t => t.Text).Should().Contain("A");
                var body = reader.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
                body.GetVisualAncestors().OfType<ScrollViewer>().First().Bounds.Height
                    .Should().BeGreaterThan(60, "a long subject must not push the text out of sight");
                foreach (var control in visible)
                {
                    control.TranslatePoint(new Point(control.Bounds.Width, 0), window)!.Value.X
                        .Should().BeLessThanOrEqualTo(800.5, (control as TextBlock)?.Text ?? control.ToString());
                }

                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies every address of the header is a named button with a menu, many recipients stay inside the narrowest
    /// window, and they do not push the text out of sight.
    /// </summary>
    [Fact]
    public async Task MainWindow_ManyRecipientsAt800_ShowsAddressButtonsWithMenu()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                scenario.ContactNames["alice@example.com"] = "Alice Smith";
                var recipients = string.Join(", ", Enumerable.Range(0, 40).Select(i => $"person_{i}@example.com"))
                    + $", {new string('r', 120)}@example.com";
                scenario.Messages[1] = Swiftlet.Domain.Messages.MailMessage.Create(
                    scenario.Account.Id,
                    scenario.Inbox.Id,
                    2,
                    "To everyone",
                    "Alice",
                    "alice@example.com",
                    recipients,
                    new DateTimeOffset(2026, 1, 1, 1, 0, 0, TimeSpan.Zero),
                    "text",
                    null,
                    "<2@example.com>",
                    true);
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel, Width = 800, Height = 480 };
                Render(window, "main-window-recipients", "en");

                var reader = window.FindControl<Control>("ReaderPane")!;
                var buttons = reader.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("address")).ToList();
                buttons.Should().HaveCount(42);
                UiQueries.ButtonCaptions(window).Should().Contain("Alice Smith <alice@example.com>");
                foreach (var button in buttons)
                {
                    button.TranslatePoint(new Point(button.Bounds.Width, 0), window)!.Value.X.Should().BeLessThanOrEqualTo(800.5);
                }

                var body = reader.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
                body.GetVisualAncestors().OfType<ScrollViewer>().First().Bounds.Height.Should().BeGreaterThan(60);

                var sender = buttons.Single(b => ReferenceEquals(b.DataContext, scenario.ViewModel.SelectedMessage!.SenderAddress));
                var point = sender.TranslatePoint(new Point(10, 8), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                var flyout = (MenuFlyout)sender.Flyout!;
                flyout.IsOpen.Should().BeTrue();
                Snapshot(window, "main-window-address-menu");
                var items = flyout.Items.OfType<MenuItem>().ToList();
                items.Select(i => i.Header).Should().Equal("View contact", "Write email", "Show messages", "Copy address");
                items[3].Command!.Execute(null);
                scenario.Dialogs.CopiedTexts.Should().Equal("alice@example.com");
                flyout.Hide();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the message context menu offers the sender and recipients for the address book.
    /// </summary>
    [Fact]
    public async Task MainWindow_MessageContextMenu_ListsContactTargets()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Localizer.SetPreference("en");
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-contact-menu", "en");
                var list = window.GetVisualDescendants().OfType<ListBox>().First(l => l.ItemCount == 2);

                var row = list.GetVisualDescendants().OfType<ListBoxItem>().First();
                var rowPoint = row.TranslatePoint(new Point(10, 10), window)!.Value;
                window.MouseDown(rowPoint, MouseButton.Right);
                window.MouseUp(rowPoint, MouseButton.Right);
                Dispatcher.UIThread.RunJobs();
                var menu = list.ContextMenu!;
                menu.IsOpen.Should().BeTrue();
                Dispatcher.UIThread.RunJobs();
                var add = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Add to contacts"));
                add.IsEffectivelyEnabled.Should().BeTrue();
                add.IsSubMenuOpen = true;
                Dispatcher.UIThread.RunJobs();
                Snapshot(window, "main-window-contact-menu-open");
                var entry = (MenuItem)add.ContainerFromIndex(0)!;
                entry.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)
                    .Should().Contain("From: Alice <alice@example.com>");

                entry.Command!.Execute(null);

                scenario.Dialogs.ContactsRequests.Should().ContainSingle()
                    .Which!.Address.Should().Be("alice@example.com");
                var correspondence = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Messages with"));
                correspondence.IsEffectivelyEnabled.Should().BeTrue();
                add.IsSubMenuOpen = false;
                correspondence.IsSubMenuOpen = true;
                Dispatcher.UIThread.RunJobs();
                Snapshot(window, "main-window-correspondence-menu-open");
                ((MenuItem)correspondence.ContainerFromIndex(0)!).Command.Should().NotBeNull();
                menu.Close();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the attachment preview window shows the file, then a thumbnail or text, and replaces the loading message.
    /// </summary>
    [Fact]
    public async Task AttachmentPreviewWindow_LoadedContent_ShowsTextAndThumbnail()
    {
        await DispatchAsync(
            () =>
            {
                var account = TestData.Account();
                var message = TestData.Message(account, TestData.Folder(account, "INBOX", Swiftlet.Domain.Folders.FolderRole.Inbox), 1, "Hello");
                message.AddAttachment("notes.txt", "text/plain", 2048);
                var attachment = new Swiftlet.Desktop.ViewModels.Main.AttachmentItemViewModel(
                    account.Id, message.Attachments[0], _ => Task.CompletedTask, _ => Task.CompletedTask);
                var viewModel = new Swiftlet.Desktop.ViewModels.Main.AttachmentPreviewViewModel(attachment, TestLocalizer.Chinese());
                var window = new AttachmentPreviewWindow { DataContext = viewModel };
                Render(window, "attachment-preview-loading");
                window.FindControl<TextBlock>("PreviewMessage")!.IsVisible.Should().BeTrue();

                viewModel.Apply(new Swiftlet.Application.Abstractions.AttachmentPreview(
                    Swiftlet.Application.Abstractions.AttachmentPreviewKind.Text, Text: "第一行\nsecond line", Truncated: true));
                Snapshot(window, "attachment-preview-text");

                window.FindControl<TextBlock>("PreviewMessage")!.IsVisible.Should().BeFalse();
                var text = window.FindControl<TextBlock>("PreviewText")!;
                text.IsVisible.Should().BeTrue();
                text.Text.Should().Contain("second line");
                var hint = window.FindControl<TextBlock>("PreviewHint")!;
                hint.IsEffectivelyVisible.Should().BeTrue();
                hint.Text.Should().Be("点击附件即可打开");
                window.Close();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies each attachment of a new message has a named remove button, and the address rows are borderless.
    /// </summary>
    [Fact]
    public async Task ComposeWindow_WithAttachment_ShowsNamedRemoveButton()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var account = TestData.Account();
                var dialogs = new FakeDialogService();
                var notes = Path.Combine(Path.GetTempPath(), "swiftlet-missing-notes.txt");
                await File.WriteAllTextAsync(notes, "x", TestContext.Current.CancellationToken);
                dialogs.PickedFiles.Add(notes);
                var viewModel = new ComposeViewModel(
                    new FakeDispatcher(),
                    dialogs,
                    TestLocalizer.English(),
                    [account],
                    new ComposeRequest(ComposeMode.New, account.Id, string.Empty, string.Empty, string.Empty, null));
                await viewModel.AddAttachmentsCommand.ExecuteAsync(null);
                var window = new ComposeWindow { DataContext = viewModel };
                Render(window, "compose-attachment", "en");

                window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).Should().Contain(t => t != null && t.StartsWith("swiftlet-missing-notes.txt", StringComparison.Ordinal));
                var remove = window.GetVisualDescendants().OfType<Button>()
                    .Single(b => UiQueries.Caption(b) == "Remove attachment");
                ToolTip.GetTip(remove).Should().Be("Remove attachment");
                window.GetVisualDescendants().OfType<TextBox>().Where(t => t.Classes.Contains("flat")).Should().HaveCount(2);
                var recipientBoxes = window.GetVisualDescendants().OfType<RecipientBox>().ToList();
                recipientBoxes.Should().HaveCount(3).And.OnlyContain(b => b.Classes.Contains("flat"));
                recipientBoxes[0].GetVisualDescendants().OfType<Border>().First(b => b.Name == "PART_BorderElement")
                    .BorderThickness.Should().Be(new Thickness(0));
                var border = window.GetVisualDescendants().OfType<TextBox>().First(t => t.Classes.Contains("flat"))
                    .GetVisualDescendants().OfType<Border>().First(b => b.Name == "PART_BorderElement");
                border.BorderThickness.Should().Be(new Thickness(0));

                remove.Command!.Execute(null);

                viewModel.Attachments.Should().BeEmpty();
                window.Close();
                File.Delete(notes);
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Creates a loaded contacts view model with three contacts and two collected addresses.
    /// </summary>
    /// <param name="localizer">The localizer.</param>
    /// <returns>The view model.</returns>
    private static async Task<ContactsViewModel> CreateContactsAsync(ILocalizer localizer)
    {
        var dispatcher = new FakeDispatcher();
        dispatcher.On<Swiftlet.Application.Contacts.GetAddressBookQuery>(_ => new Swiftlet.Application.Contacts.AddressBook(
            [
                Swiftlet.Domain.Contacts.Contact.Create(
                    "三", "张", ["zhang@example.com", "zhangsan@work.example.com"], ["+86 138 0000 0000"], "Acme", "同事"),
                Swiftlet.Domain.Contacts.Contact.Create("Alice", "Walker", ["alice@example.com"]),
                Swiftlet.Domain.Contacts.Contact.Create("Ben", "Ortiz", ["ben@example.com"], company: "Northwind"),
            ],
            [
                new("bob@example.com", "Bob", DateTimeOffset.UnixEpoch),
                new("newsletter@example.org", string.Empty, DateTimeOffset.UnixEpoch),
            ]));
        var viewModel = new ContactsViewModel(dispatcher, new FakeDialogService(), localizer);
        await viewModel.InitializeAsync();
        return viewModel;
    }

    /// <summary>
    /// Verifies every dialog replaces the system title bar with the frame, keeping the system border.
    /// </summary>
    [Fact]
    public async Task Dialogs_Frame_ReplacesSystemTitleBar()
    {
        await DispatchAsync(
            () =>
            {
                Window[] windows =
                [
                    new AddAccountWindow(), new EditAccountWindow(), new SettingsWindow(), new LabelManagerWindow(),
                    new ClassifyWindow(), new ContactsWindow(), new UpdateWindow(), new StartupWindow(),
                    ConfirmWindow.Create("Delete", "Delete everything?", "Delete", "Cancel"),
                ];
                foreach (var window in windows)
                {
                    var name = window.Content?.ToString();
                    window.Content.Should().BeOfType<DialogFrame>(window.GetType().Name);
                    window.CanMaximize.Should().BeFalse(name);

                    // macOS keeps its own title bar with the window buttons; the other systems get the frame's title row.
                    var custom = DialogFrame.UsesCustomChrome(OperatingSystem.IsMacOS());
                    window.WindowDecorations.Should().Be(custom ? WindowDecorations.BorderOnly : WindowDecorations.Full, name);
                    window.ExtendClientAreaToDecorationsHint.Should().Be(custom, name);
                }

                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the title row shows the window title, follows its changes and has a named close button that closes.
    /// </summary>
    [Fact]
    public async Task DialogFrame_TitleRow_ShowsTitleAndCloses()
    {
        await DispatchAsync(
            () =>
            {
                var window = ConfirmWindow.Create("Delete", "Delete everything?", "Delete", "Cancel");
                var closed = false;
                window.Closed += (_, _) => closed = true;
                Render(window, "dialog-frame", "en");
                if (!DialogFrame.UsesCustomChrome(OperatingSystem.IsMacOS()))
                {
                    // The system title bar shows the title and has the window buttons instead.
                    window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_TitleRow").IsVisible.Should().BeFalse();
                    window.Close();
                    return Task.CompletedTask;
                }

                var title = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "TitleText");
                title.Text.Should().Be("Delete");

                window.Title = "Remove";
                Dispatcher.UIThread.RunJobs();

                title.Text.Should().Be("Remove");
                var button = TitleCloseButton(window);
                UiQueries.Caption(button).Should().Be("Close");
                ToolTip.GetTip(button).Should().Be("Close");
                button.GetVisualDescendants().OfType<PathIcon>().Single().Bounds.Width.Should().Be(12);

                Click(window, button);

                closed.Should().BeTrue();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the collapsed action bar can be reached with the keyboard: its handle is named and focusable, and focusing
    /// it by Tab expands the bar. Moving the focus on to the first action cannot be observed headlessly, where no control
    /// takes the focus.
    /// </summary>
    [Fact]
    public async Task ReaderActionBar_HandleFocusedByTab_Expands()
    {
        await DispatchAsync(
            () =>
            {
                var bar = new ReaderActionBar();
                var window = new Window { Width = 700, Height = 200, Content = bar };
                Render(window, "reader-action-bar-keyboard", "en");
                var handle = bar.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Handle");

                handle.Focusable.Should().BeTrue();
                AutomationProperties.GetName(handle).Should().Be("Message actions");
                UiQueries.ReaderActions(window)!.Classes.Contains(HoverExpand.ExpandedClass).Should().BeFalse();

                window.Activate();
                handle.Focus(NavigationMethod.Tab);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                UiQueries.ReaderActions(window)!.Classes.Contains(HoverExpand.ExpandedClass).Should().BeTrue();
                window.Close();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the system's wish for less motion and the user's setting both have to allow the animations.
    /// </summary>
    /// <param name="setting">Whether the setting allows animations.</param>
    /// <param name="systemReduces">Whether the system asks for less motion.</param>
    /// <param name="expected">Whether the interface animates.</param>
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void SystemMotion_Effective_NeedsBothToAllow(bool setting, bool systemReduces, bool expected)
    {
        SystemMotion.Effective(setting, systemReduces).Should().Be(expected);
    }

    /// <summary>
    /// Verifies reading the system preference never fails on the platform running the tests.
    /// </summary>
    [Fact]
    public void SystemMotion_Reduces_ReadsWithoutFailing()
    {
        var act = () => SystemMotion.Reduces();

        act.Should().NotThrow();
    }

    /// <summary>
    /// Verifies the settings window of macOS names the pane in its title, cannot be minimized, and opens on the last pane.
    /// </summary>
    [Fact]
    public async Task SettingsWindow_OnMacOS_NamesPaneAndRemembersIt()
    {
        SettingsWindow.UsesMacConventions(isMacOS: true).Should().BeTrue();
        SettingsWindow.UsesMacConventions(isMacOS: false).Should().BeFalse();
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS follows the conventions of a settings window.");
        await DispatchAsync(
            () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var viewModel = new SettingsViewModel(new FakeAppSettings(), LocalizationManager.Instance, new FakeRemoteImageRules());
                var window = new SettingsWindow { DataContext = viewModel };
                window.CanMinimize.Should().BeFalse();
                Render(window, "settings-mac-title", "en");
                window.Title.Should().Be("General");

                window.GetVisualDescendants().OfType<TabControl>().Single().SelectedIndex = 1;
                window.Title.Should().Be("Appearance");
                window.Close();

                // The next window opens on the pane that was shown last.
                var again = new SettingsWindow { DataContext = viewModel };
                again.RestoreLastPage();
                Render(again, "settings-mac-restored", "en");
                again.Title.Should().Be("Appearance");
                again.Close();

                // Leave the first pane for the other tests.
                var last = new SettingsWindow { DataContext = viewModel };
                last.RestoreLastPage();
                Render(last, "settings-mac-reset", "en");
                last.GetVisualDescendants().OfType<TabControl>().Single().SelectedIndex = 0;
                last.Close();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies only macOS keeps the system title bar, and that a fixed height loses the title row there but not below it.
    /// </summary>
    [Fact]
    public void DialogFrame_Platform_DecidesTitleRowAndHeights()
    {
        DialogFrame.UsesCustomChrome(isMacOS: true).Should().BeFalse();
        DialogFrame.UsesCustomChrome(isMacOS: false).Should().BeTrue();

        DialogFrame.WithoutTitleRow(520).Should().Be(480);
        DialogFrame.WithoutTitleRow(double.NaN).Should().Be(double.NaN);
        DialogFrame.WithoutTitleRow(double.PositiveInfinity).Should().Be(double.PositiveInfinity);
        DialogFrame.WithoutTitleRow(0).Should().Be(0);
        DialogFrame.WithoutTitleRow(40).Should().Be(40);
    }

    /// <summary>
    /// Verifies the smallest icon button is still a 20 by 20 target, the smallest size for a desktop control.
    /// </summary>
    [Fact]
    public async Task PagerButton_Rendered_IsAtLeast20Square()
    {
        await DispatchAsync(
            () =>
            {
                var button = new Button
                {
                    Classes = { "icon", "pager" },
                    Content = new PathIcon { Data = Avalonia.Application.Current!.FindResource("Icon.Close") as Avalonia.Media.Geometry },
                };
                var window = new Window { Width = 200, Height = 100, Content = button };
                Render(window, "pager-button", "en");

                button.Bounds.Width.Should().BeGreaterThanOrEqualTo(20);
                button.Bounds.Height.Should().BeGreaterThanOrEqualTo(20);
                window.Close();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the frame draws no footer bar without buttons, and with buttons shows them in order, at the right, all at
    /// least 88 wide, below the content.
    /// </summary>
    [Fact]
    public async Task DialogFrame_Footer_DrawsBarForItsButtons()
    {
        await DispatchAsync(
            () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var frame = new DialogFrame { Content = new TextBlock { Text = "Body" } };
                var window = new Window { Width = 400, Height = 240, Content = frame };
                Render(window, "dialog-frame-footer", "en");
                var bar = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_Footer");
                bar.IsVisible.Should().BeFalse();

                frame.Footer.Add(new Button { Content = "Cancel" });
                frame.Footer.Add(new Button { Content = "Save", Classes = { "accent" } });
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                bar.IsVisible.Should().BeTrue();
                AssertDialogFooter(window, "Cancel", "Save");
                var body = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Body");
                body.TranslatePoint(default, window)!.Value.Y.Should().BeLessThan(bar.TranslatePoint(default, window)!.Value.Y);
                window.Close();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the dialogs that list their buttons in the frame footer get the same bar.
    /// </summary>
    [Fact]
    public async Task Dialogs_FooterButtons_ShareOneLayout()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var localizer = LocalizationManager.Instance;
                var labels = new LabelManagerViewModel(new FakeDispatcher(), new FakeDialogService(), localizer);
                var editLabel = new EditLabelViewModel(localizer, "Work", "#E53935");
                var addAccount = new AddAccountViewModel(new FakeDispatcher(), localizer);
                var editAccount = new EditAccountViewModel(new FakeDispatcher(), new FakeDialogService(), localizer);
                editAccount.Load(TestData.Account(), []);
                var settings = new SettingsViewModel(new FakeAppSettings(), localizer, new FakeRemoteImageRules());
                await Task.CompletedTask;

                (Window Window, string[] Captions)[] cases =
                [
                    (new LabelManagerWindow { DataContext = labels }, ["Close"]),
                    (new EditLabelWindow { DataContext = editLabel }, ["Cancel", "Save"]),
                    (new AddAccountWindow { DataContext = addAccount }, ["Cancel", localizer["AddAccount_Add"]]),
                    (new EditAccountWindow { DataContext = editAccount }, ["Cancel", localizer["EditAccount_Save"]]),
                    (new SettingsWindow { DataContext = settings }, ["Close"]),
                ];
                foreach (var (window, captions) in cases)
                {
                    Render(window, "dialog-footer-" + window.GetType().Name, "en");
                    AssertDialogFooter(window, captions);
                    window.Close();
                }
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Checks the buttons of the dialog footer: the captions in order, each at least 88 wide, the group at the right.
    /// </summary>
    /// <param name="window">The rendered window.</param>
    /// <param name="captions">The captions of the buttons, left to right.</param>
    private static void AssertDialogFooter(Window window, params string[] captions)
    {
        var bar = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_Footer");
        var buttons = bar.GetVisualDescendants().OfType<Button>().ToList();
        buttons.Select(b => b.Content as string).Should().Equal(captions);
        buttons.Should().OnlyContain(b => b.MinWidth == 88 && b.Bounds.Width >= 88);
        var xs = buttons.Select(b => b.TranslatePoint(default, window)!.Value.X).ToList();
        xs.Should().BeInAscendingOrder();
        var last = buttons[^1];
        (xs[^1] + last.Bounds.Width).Should().BeGreaterThan(window.Bounds.Width - 40);
    }

    /// <summary>
    /// Verifies closing the contacts window from its title row asks before unsaved changes are dropped.
    /// </summary>
    /// <param name="confirmed">Whether the user drops the changes.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ContactsWindow_TitleRowCloseWithUnsavedChanges_AsksFirst(bool confirmed)
    {
        // macOS has no title row of the frame: its system close button is a close by the user, which a headless test cannot
        // simulate.
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "The frame draws no title row on macOS.");
        await DispatchAsync(
            async () =>
            {
                var dialogs = new FakeDialogService { ConfirmResult = confirmed };
                var dispatcher = new FakeDispatcher();
                dispatcher.On<Swiftlet.Application.Contacts.GetAddressBookQuery>(
                    _ => new Swiftlet.Application.Contacts.AddressBook([], []));
                var viewModel = new ContactsViewModel(dispatcher, dialogs, TestLocalizer.English());
                await viewModel.InitializeAsync();
                viewModel.NewCommand.Execute(null);
                viewModel.FirstName = "typed";
                var window = new ContactsWindow { DataContext = viewModel };
                var closeRequested = false;
                viewModel.CloseRequested += (_, _) => closeRequested = true;
                Render(window, "contacts-title-close", "en");

                Click(window, TitleCloseButton(window));

                dialogs.Confirmations.Should().ContainSingle();
                closeRequested.Should().Be(confirmed);

                // Dropping the changes lets the test close the window.
                dialogs.ConfirmResult = true;
                viewModel.CancelCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies every way to delete something in the contacts window is a named button showing the trash icon.
    /// </summary>
    [Fact]
    public async Task ContactsWindow_DeleteButtons_ShowTrashIcon()
    {
        await DispatchAsync(
            async () =>
            {
                var viewModel = await CreateContactsAsync(TestLocalizer.English());
                var window = new ContactsWindow { DataContext = viewModel };
                Render(window, "contacts-delete-buttons", "en");
                viewModel.SelectedContact = viewModel.Contacts[0];
                viewModel.EditCommand.Execute(null);
                Snapshot(window, "contacts-delete-buttons-form");

                var trash = (Avalonia.Media.Geometry)window.FindResource("Icon.Delete")!;
                var buttons = window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)
                    .Where(b => b.Content is PathIcon icon && icon.Data == trash).ToList();

                // The contact itself, its address and the empty phone row.
                buttons.Select(UiQueries.Caption).Should().BeEquivalentTo(
                    "Delete", "Remove email address", "Remove phone number");
                buttons.Should().OnlyContain(b => b.Classes.Contains("danger") && ToolTip.GetTip(b) != null);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Finds the close button of the title row of a dialog.
    /// </summary>
    /// <param name="window">The shown dialog.</param>
    /// <returns>The button.</returns>
    private static Button TitleCloseButton(Window window)
    {
        return window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "TitleCloseButton");
    }

    /// <summary>
    /// Clicks the middle of a control with the pointer.
    /// </summary>
    /// <param name="window">The window showing the control.</param>
    /// <param name="control">The control.</param>
    private static void Click(Window window, Control control)
    {
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    /// Verifies the confirmation window answers Enter and Escape with Cancel and marks the confirming button as destructive.
    /// </summary>
    [Fact]
    public async Task ConfirmWindow_Create_CancelIsDefaultAndOkIsDanger()
    {
        await DispatchAsync(
            () =>
            {
                var window = ConfirmWindow.Create("Delete", "Delete everything?", "Delete", "Cancel");
                Render(window, "confirm", "en");

                var buttons = window.GetVisualDescendants().OfType<Button>().ToList();
                var ok = buttons.Single(b => UiQueries.Caption(b) == "Delete");
                var cancel = buttons.Single(b => UiQueries.Caption(b) == "Cancel");
                ok.Classes.Should().Contain("danger");
                ok.IsDefault.Should().BeFalse();
                cancel.IsDefault.Should().BeTrue();
                cancel.IsCancel.Should().BeTrue();
                window.Title.Should().Be("Delete");
                window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).Should().Contain("Delete everything?");
                window.Close();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Renders every window in the dark theme, where each takes the dark background, and checks its icon-only buttons
    /// are named.
    /// </summary>
    [Fact]
    public async Task AllWindows_DarkTheme_UseDarkBackgroundAndNameIconButtons()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("zh-Hans");
                var scenario = new MainWindowViewModelTests.Scenario();
                scenario.Messages[1].AddAttachment("quarterly-report.pdf", "application/pdf", 1_250_000);
                scenario.Messages[0].AddLabel(scenario.Work);
                await scenario.StartAsync();
                scenario.ViewModel.SelectedMessage = scenario.ViewModel.Messages[0];
                await scenario.ViewModel.WhenIdleAsync();
                var localizer = TestLocalizer.Chinese();
                var account = TestData.Account();
                var dialogs = new FakeDialogService();
                dialogs.PickedFiles.Add("notes.txt");
                var compose = new ComposeViewModel(
                    new FakeDispatcher(), dialogs, localizer, [account],
                    new ComposeRequest(ComposeMode.Reply, account.Id, "alice@example.com", "Re: Hello", "> quoted", null));
                await compose.AddAttachmentsCommand.ExecuteAsync(null);
                var dispatcher = new FakeDispatcher();
                dispatcher.On<Swiftlet.Application.Labels.GetLabelsQuery>(_ =>
                    (IReadOnlyList<Swiftlet.Domain.Labels.Label>)new List<Swiftlet.Domain.Labels.Label> { scenario.Work });
                var labels = new LabelManagerViewModel(dispatcher, new FakeDialogService(), LocalizationManager.Instance);
                await labels.InitializeAsync();
                var protection = new FakeDatabaseProtection();
                protection.Results.Enqueue(new Swiftlet.Infrastructure.Persistence.Encryption.DatabaseProtectionResult(
                    Swiftlet.Infrastructure.Persistence.Encryption.DatabaseProtectionProblem.KeyLost));
                var startup = new StartupViewModel(
                    protection, localizer, new FakeDialogService(), new FakeUiThread(), _ => Task.FromResult<string?>(null));
                await startup.RunCommand.ExecuteAsync(null);
                var editAccount = new EditAccountViewModel(new FakeDispatcher(), new FakeDialogService(), localizer);
                editAccount.Load(account, []);
                scenario.ViewModel.Filter.IsExpanded = true;
                var contacts = await CreateContactsAsync(localizer);
                var application = Avalonia.Application.Current!;
                application.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
                try
                {
                    (string Name, Window Window)[] windows =
                    [
                        ("main", new MainWindow { DataContext = scenario.ViewModel }),
                        ("compose", new ComposeWindow { DataContext = compose }),
                        ("add-account", new AddAccountWindow { DataContext = new AddAccountViewModel(new FakeDispatcher(), localizer) { Email = "me@corp.example", Password = "x" } }),
                        ("edit-account", new EditAccountWindow { DataContext = editAccount }),
                        ("settings", new SettingsWindow { DataContext = new SettingsViewModel(new FakeAppSettings(), localizer, new FakeRemoteImageRules()) }),
                        ("labels", new LabelManagerWindow { DataContext = labels }),
                        ("contacts", new ContactsWindow { DataContext = contacts }),
                        ("startup", new StartupWindow { DataContext = startup }),
                        ("confirm", ConfirmWindow.Create("删除", "确定删除这封邮件吗？", "删除", "取消")),
                        ("new-mail", new NewMailWindow
                        {
                            DataContext = new NewMailViewModel(
                                new Swiftlet.Application.Sync.NewMailEventArgs(
                                    account.Id, account.EmailAddress, [Summary("Alice", "Hello", DateTimeOffset.UnixEpoch)]),
                                QuickActionDispatcher(),
                                localizer,
                                () => { }),
                        }),
                    ];
                    foreach (var (name, window) in windows)
                    {
                        Render(window, $"dark-{name}");

                        // The pop-up is a transparent window around a card with round corners.
                        var background = window is NewMailWindow
                            ? window.FindControl<Border>("Card")!.Background
                            : window.Background;
                        // The main and compose windows show the sidebar color around their panels.
                        var expected = window switch
                        {
                            NewMailWindow => "#1B232B",
                            MainWindow or ComposeWindow => "#161C22",
                            _ => "#12171C",
                        };
                        Color(background).Should().Be(Avalonia.Media.Color.Parse(expected), name);
                        // Scroll bar buttons belong to control templates, so only plain buttons are checked.
                        window.GetVisualDescendants().OfType<Button>().Where(b => b.GetType() == typeof(Button) && b.Content is PathIcon)
                            .Should().OnlyContain(
                            b => !string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(b))
                                && !string.IsNullOrEmpty(ToolTip.GetTip(b) as string),
                            name);
                        window.Close();
                    }

                    var about = new AboutViewModel(new FakeDialogService(), localizer, new Swiftlet.Desktop.Hosting.AppPaths("data"));
                    var settings = new SettingsWindow
                    {
                        DataContext = new SettingsViewModel(
                            new FakeAppSettings(), localizer, new FakeRemoteImageRules(), protection, about: about),
                    };
                    Render(settings, "dark-settings-general");
                    foreach (var (index, page) in ((int, string)[])[(1, "appearance"), (2, "startup"), (3, "sync"), (4, "privacy"), (5, "performance"), (7, "about")])
                    {
                        SelectSettingsPage(settings, index, $"dark-settings-{page}");
                    }

                    settings.Close();
                }
                finally
                {
                    application.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
                }
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Describes an announced message.
    /// </summary>
    /// <param name="sender">The sender name.</param>
    /// <param name="subject">The subject.</param>
    /// <param name="sentAt">When it was sent.</param>
    /// <returns>The summary.</returns>
    private static Swiftlet.Application.Sync.NewMailSummary Summary(string sender, string subject, DateTimeOffset sentAt)
    {
        return new Swiftlet.Application.Sync.NewMailSummary(
            sender,
            "sender@example.com",
            subject,
            sentAt,
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Shall we meet at noon? I booked a table near the office, tell me whether that works for you.",
            "Hi,\n\nShall we meet at noon? I booked a table near the office, tell me whether that works for you.\n\nThe menu is attached, the vegetarian options are marked.\nIf you prefer another place, say so before ten.\n\nBest,\nAlice",
            ["menu.pdf", "map.png", "directions-to-the-restaurant.docx", "extra.txt"]);
    }

    /// <summary>
    /// Creates a dispatcher answering that messages can be deleted but not archived.
    /// </summary>
    /// <returns>The dispatcher.</returns>
    private static FakeDispatcher QuickActionDispatcher()
    {
        var dispatcher = new FakeDispatcher();
        dispatcher.On<Swiftlet.Application.Messages.GetQuickActionsQuery>(
            _ => new Swiftlet.Application.Messages.QuickActionAvailability(true, false));
        return dispatcher;
    }

    /// <summary>
    /// Verifies the new mail pop-up shows its texts in both themes, and its buttons are named and work.
    /// </summary>
    /// <param name="language">The language.</param>
    /// <param name="expectedTitle">The expected heading.</param>
    [Theory]
    [InlineData("en", "2 new messages")]
    [InlineData("zh-Hans", "2 封新邮件")]
    public async Task NewMailPopup_ShowsTextsAndClosesFromItsButton(string language, string expectedTitle)
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference(language);
                var arrival = new Swiftlet.Application.Sync.NewMailEventArgs(
                    Guid.NewGuid(),
                    "me@example.com",
                    [
                        Summary("Alice", "A rather long subject that has to wrap onto a second line and then be cut off with an ellipsis", DateTimeOffset.UnixEpoch.AddDays(1)),
                        Summary("Bob", "Earlier", DateTimeOffset.UnixEpoch),
                    ]);
                using var viewModel = new NewMailViewModel(arrival, QuickActionDispatcher(), LocalizationManager.Instance, () => { });
                await viewModel.AvailabilityLoad;
                var presenter = new AvaloniaNewMailPresenter();
                var closeRequests = 0;
                viewModel.CloseRequested += (_, _) =>
                {
                    closeRequests++;
                    presenter.Close();
                };

                presenter.Show(viewModel);
                var window = presenter.Window!;
                Snapshot(window, $"new-mail-{language}");

                window.ShowActivated.Should().BeFalse();
                window.TransparencyLevelHint.Should().Equal(WindowTransparencyLevel.Transparent);
                Color(window.Background).A.Should().Be(0);
                window.FindControl<Border>("Card")!.CornerRadius.Should().Be(new CornerRadius(12));
                window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)
                    .Should().Contain([expectedTitle, "Alice"]);
                var buttons = window.GetVisualDescendants().OfType<Button>().ToList();
                buttons.Select(b => b.Name).Should().BeEquivalentTo(
                    "CloseButton", "OpenButton", "CopyCodeButton", "PreviousButton", "NextButton",
                    "StarButton", "MarkReadButton", "ArchiveButton", "DeleteButton");
                window.FindControl<Border>("CodeBar")!.IsVisible.Should().BeFalse();
                buttons.Should().OnlyContain(b => !string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(b)));
                buttons.Single(b => b.Name == "DeleteButton").IsEffectivelyEnabled.Should().BeTrue();
                var archive = buttons.Single(b => b.Name == "ArchiveButton");
                archive.IsEffectivelyEnabled.Should().BeFalse();
                ToolTip.GetShowOnDisabled(archive).Should().BeTrue();

                var pager = window.FindControl<Border>("Pager")!;
                pager.IsEffectivelyVisible.Should().BeTrue();
                pager.GetVisualDescendants().OfType<Button>().Select(b => b.Bounds.Size)
                    .Should().Equal(new Size(24, 24), new Size(24, 24));
                pager.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)
                    .Should().Contain(viewModel.Position);

                // The action row must not move when the shown message has shorter texts.
                var height = window.Bounds.Height;
                viewModel.NextCommand.Execute(null);
                await viewModel.AvailabilityLoad;
                Snapshot(window, $"new-mail-second-{language}");
                window.Bounds.Height.Should().Be(height);

                buttons.Single(b => b.Name == "CloseButton").Command!.Execute(null);

                closeRequests.Should().Be(1);
                presenter.Window.Should().BeNull();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies a pop-up window closed from outside tells its view model.
    /// </summary>
    [Fact]
    public async Task NewMailPopup_ClosedByWindowSystem_RequestsClose()
    {
        await DispatchAsync(
            () =>
            {
                var arrival = new Swiftlet.Application.Sync.NewMailEventArgs(
                    Guid.NewGuid(), "me@example.com", [Summary("Alice", "Hello", DateTimeOffset.UnixEpoch)]);
                using var viewModel = new NewMailViewModel(arrival, QuickActionDispatcher(), LocalizationManager.Instance, () => { });
                var presenter = new AvaloniaNewMailPresenter();
                var closeRequests = 0;
                viewModel.CloseRequested += (_, _) => closeRequests++;
                presenter.Show(viewModel);

                // There is nothing to move between with a single message.
                presenter.Window!.FindControl<Border>("Pager")!.IsVisible.Should().BeFalse();

                presenter.Window!.Close();

                closeRequests.Should().Be(1);
                presenter.Window.Should().BeNull();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the tree shows the unread badge next to the inbox and its account, and none next to a folder without
    /// unread mail.
    /// </summary>
    [Fact]
    public async Task MainWindow_UnreadMessages_ShowBadgeInTree()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-unread");

                var badges = window.GetVisualDescendants().OfType<TextBlock>()
                    .Where(t => t.Classes.Contains("badge") && t.IsEffectivelyVisible).ToList();
                badges.Select(t => t.Text).Should().Equal("2", "2", "2", "2");
                badges.Select(t => t.DataContext).Should().Contain(scenario.ViewModel.UnifiedInbox)
                    .And.Contain(scenario.ViewModel.Accounts[0])
                    .And.Contain(scenario.ViewModel.UnifiedInbox.Children[0]);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies rows with unread mail stand out by weight and badge color, and return to normal once read.
    /// </summary>
    [Fact]
    public async Task MainWindow_RowsWithUnreadMail_AreHighlighted()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-unread-highlight");
                var account = scenario.ViewModel.Accounts[0];
                var inbox = account.Folders.Single(f => f.Folder.Id == scenario.Inbox.Id);
                var sent = account.Folders.Single(f => f.Folder.Id == scenario.Sent.Id);
                object[] unreadRows = [scenario.ViewModel.UnifiedInbox, scenario.ViewModel.UnifiedInbox.Children[0], account, inbox];

                foreach (var row in unreadRows)
                {
                    RowName(window, row).FontWeight.Should().Be(Avalonia.Media.FontWeight.SemiBold);
                }

                RowName(window, sent).FontWeight.Should().Be(Avalonia.Media.FontWeight.Normal);
                foreach (var badge in VisibleBadges(window))
                {
                    badge.FontWeight.Should().Be(Avalonia.Media.FontWeight.SemiBold);
                    Color(badge.Foreground).Should().Be(Token(window, "Brush.AccentText"));
                }

                inbox.UnreadCount = 0;
                account.UnreadCount = 0;
                scenario.ViewModel.UnifiedInbox.Children[0].UnreadCount = 0;
                scenario.ViewModel.UnifiedInbox.UnreadCount = 0;
                Snapshot(window, "main-window-unread-read");

                foreach (var row in unreadRows)
                {
                    RowName(window, row).FontWeight.Should().Be(Avalonia.Media.FontWeight.Normal);
                }

                VisibleBadges(window).Should().BeEmpty();
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies each unread badge sits right after its folder name, however wide the sidebar is.
    /// </summary>
    [Fact]
    public async Task MainWindow_UnreadBadges_FollowFolderName()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-unread-narrow");
                var sidebar = (Grid)window.FindControl<Border>("Sidebar")!.Parent!;

                foreach (var width in (double[])[220, 360])
                {
                    sidebar.ColumnDefinitions[0].Width = new GridLength(width);
                    Snapshot(window, $"main-window-unread-{width}");

                    var badges = VisibleBadges(window);
                    badges.Should().HaveCount(4);
                    foreach (var badge in badges)
                    {
                        var name = ((Panel)badge.Parent!).Children.OfType<TextBlock>().Single(t => t != badge);
                        (badge.Bounds.Left - name.Bounds.Right).Should().BeApproximately(8, 1, $"the sidebar is {width} wide");
                    }
                }

                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies a long folder name is trimmed so that its unread badge stays visible, left of the scroll bar.
    /// </summary>
    [Fact]
    public async Task MainWindow_UnreadBadges_LongName_StayClearOfScrollBar()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                var folder = TestData.Folder(scenario.Account, new string('W', 80), Swiftlet.Domain.Folders.FolderRole.Other);
                scenario.Dispatcher.On<Swiftlet.Application.Queries.GetFoldersQuery>(
                    _ => new List<Swiftlet.Domain.Folders.MailFolder> { folder });
                scenario.Dispatcher.On<Swiftlet.Application.Queries.GetUnreadCountsQuery>(
                    _ => new Dictionary<Guid, int> { [folder.Id] = 123 });
                await scenario.StartAsync();
                var window = new MainWindow { DataContext = scenario.ViewModel };
                Render(window, "main-window-unread-long-name");

                var tree = window.GetVisualDescendants().OfType<TreeView>().Single();
                var badge = VisibleBadges(window).Single(b => b.DataContext is FolderNodeViewModel);
                var right = badge.TranslatePoint(new Point(badge.Bounds.Width, 0), tree)!.Value.X;

                badge.Bounds.Width.Should().BeGreaterThan(0);
                right.Should().BeLessThanOrEqualTo(tree.Bounds.Width - 12);
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the unread counts are read away from the UI thread, which database calls would otherwise block.
    /// </summary>
    [Fact]
    public async Task MainWindow_UnreadCounts_AreReadOffTheUiThread()
    {
        await DispatchAsync(
            async () =>
            {
                var scenario = new MainWindowViewModelTests.Scenario();
                var onUiThread = new List<bool>();
                scenario.Dispatcher.On<Swiftlet.Application.Queries.GetUnreadCountsQuery>(_ =>
                {
                    onUiThread.Add(Dispatcher.UIThread.CheckAccess());
                    return new Dictionary<Guid, int> { [scenario.Inbox.Id] = 7 };
                });

                await scenario.StartAsync();

                onUiThread.Should().NotBeEmpty().And.OnlyContain(v => !v);
                scenario.ViewModel.UnifiedInbox.UnreadCount.Should().Be(7);
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Finds the unread badges shown in a window.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <returns>The visible badges.</returns>
    private static List<TextBlock> VisibleBadges(Window window)
    {
        return window.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.Classes.Contains("badge") && t.IsEffectivelyVisible).ToList();
    }

    /// <summary>
    /// Finds the name shown on a tree row that can carry an unread badge.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <param name="row">The node of the row.</param>
    /// <returns>The name.</returns>
    private static TextBlock RowName(Window window, object row)
    {
        var badge = window.GetVisualDescendants().OfType<TextBlock>()
            .Single(t => t.Classes.Contains("badge") && t.DataContext == row);
        return ((Panel)badge.Parent!).Children.OfType<TextBlock>().Single(t => t != badge);
    }

    /// <summary>
    /// Reads the color of a solid brush.
    /// </summary>
    /// <param name="brush">The brush.</param>
    /// <returns>The color.</returns>
    private static Avalonia.Media.Color Color(Avalonia.Media.IBrush? brush)
    {
        return brush.Should().BeAssignableTo<Avalonia.Media.ISolidColorBrush>().Which.Color;
    }

    /// <summary>
    /// Reads the color of a design token in the theme of a window.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <param name="key">The resource key.</param>
    /// <returns>The color.</returns>
    private static Avalonia.Media.Color Token(Window window, string key)
    {
        Avalonia.Application.Current!.TryGetResource(key, window.ActualThemeVariant, out var value).Should().BeTrue();
        return Color((Avalonia.Media.IBrush)value!);
    }

    /// <summary>
    /// Opens the context menu of the tree row of an account.
    /// </summary>
    /// <param name="window">The main window.</param>
    /// <param name="account">The account node.</param>
    /// <returns>The opened menu.</returns>
    private static ContextMenu OpenAccountMenu(MainWindow window, AccountNodeViewModel account)
    {
        return OpenTreeMenu(window, account);
    }

    /// <summary>
    /// Opens the context menu of the tree row of a node.
    /// </summary>
    /// <param name="window">The main window.</param>
    /// <param name="node">The node shown by the row.</param>
    /// <returns>The opened menu.</returns>
    private static ContextMenu OpenTreeMenu(MainWindow window, object node)
    {
        var row = UiQueries.MenuOwner(window, node);
        var menu = row.ContextMenu!;
        menu.Open(row);
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        return menu;
    }

    /// <summary>
    /// Verifies a translation belongs to the view that asked for it: a second view of the same message item (the reading
    /// pane and a message window share it) keeps showing the original, and closing the answer restores the first one.
    /// </summary>
    [Fact]
    public async Task MessageView_Translation_StaysInItsOwnView()
    {
        await DispatchAsync(
            async () =>
            {
                LocalizationManager.Instance.SetPreference("en");
                var scenario = new MainWindowViewModelTests.Scenario(withAi: true);
                scenario.Messages[0] = TestData.Message(scenario.Account, scenario.Inbox, 1, "Hello 1", html: "<p>original</p>");
                scenario.Dispatcher.OnStream<Swiftlet.Application.Ai.TranslateMessageQuery, Swiftlet.Application.Ai.AiOutput>(
                    (_, token) => AiAssistViewModelTests.Parts(
                        [new(Swiftlet.Application.Ai.AiOutputKind.Html, "<p>translated</p>")],
                        token));
                await scenario.StartAsync();
                var item = scenario.ViewModel.Messages.Single(m => m.Message.Id == scenario.Messages[0].Id);
                var assist = scenario.ViewModel.AiAssist!;
                var translating = new MessageView { DataContext = item, AiAssist = assist };
                var other = new MessageView { DataContext = item };
                var window = new Window { Content = new StackPanel { Children = { translating, other } } };
                window.Show();
                Dispatcher.UIThread.RunJobs();

                assist.Show(item.Message);
                assist.TranslateCommand.Execute(null);
                await assist.Running;
                Dispatcher.UIThread.RunJobs();

                translating.BodyDocument.Should().Contain("<p>translated</p>");
                other.BodyDocument.Should().Contain("<p>original</p>").And.NotContain("translated");
                item.HtmlDocument.Should().Contain("<p>original</p>");
                assist.CloseCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                translating.BodyDocument.Should().Contain("<p>original</p>");
                window.Close();
            },
            TestContext.Current.CancellationToken);
    }
}
