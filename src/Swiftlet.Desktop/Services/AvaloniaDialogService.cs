using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Swiftlet.Domain.Messages;
using Swiftlet.Desktop.ViewModels.Ai;
using Swiftlet.Application.Ai;
using Swiftlet.Application;
using Swiftlet.Application.Accounts;
using Swiftlet.Desktop.Html;
using Swiftlet.Desktop.Localization;
using Swiftlet.Desktop.Settings;
using Swiftlet.Desktop.ViewModels;
using Swiftlet.Desktop.ViewModels.Compose;
using Swiftlet.Desktop.ViewModels.Contacts;
using Swiftlet.Desktop.ViewModels.Settings;
using Swiftlet.Desktop.ViewModels.Update;
using Swiftlet.Desktop.ViewModels.Main;
using Swiftlet.Desktop.Views;
using Swiftlet.Domain.Accounts;
using Swiftlet.Domain.Folders;

namespace Swiftlet.Desktop.Services;

/// <summary>
/// The Avalonia implementation of <see cref="IDialogService"/>.
/// </summary>
/// <param name="services">The service provider used to resolve view models.</param>
public sealed class AvaloniaDialogService(IServiceProvider services) : IDialogService
{
    /// <summary>
    /// The open settings window, if any.
    /// </summary>
    private SettingsWindow? _settingsWindow;

    /// <summary>
    /// The open update window, if any.
    /// </summary>
    private UpdateWindow? _updateWindow;

    /// <summary>
    /// Gets the classic desktop lifetime of the running application.
    /// </summary>
    private static IClassicDesktopStyleApplicationLifetime? Lifetime =>
        Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;

    /// <summary>
    /// Gets the active window, falling back to the main window unless it is hidden in the tray: a hidden window cannot own
    /// a dialog.
    /// </summary>
    private static Window? ActiveWindow =>
        Lifetime?.Windows.FirstOrDefault(w => w.IsActive)
        ?? (Lifetime?.MainWindow is { IsVisible: true } main ? main : null);

    /// <inheritdoc />
    public async Task<bool> ConfirmAsync(string title, string message, string okText)
    {
        var owner = ActiveWindow;
        if (owner is null)
        {
            return false;
        }

        var localizer = services.GetRequiredService<ILocalizer>();
        var window = ConfirmWindow.Create(title, message, okText, localizer["Common_Cancel"]);
        return await window.ShowDialog<bool>(owner);
    }

    /// <inheritdoc />
    public async Task<bool> ShowAddAccountAsync()
    {
        var owner = ActiveWindow;
        if (owner is null)
        {
            return false;
        }

        var viewModel = services.GetRequiredService<AddAccountViewModel>();
        await viewModel.LoadAsync();
        var window = new AddAccountWindow { DataContext = viewModel };
        viewModel.CloseRequested += (_, added) => window.Close(added);
        return await window.ShowDialog<bool>(owner);
    }

    /// <inheritdoc />
    public async Task<UpdateAccountResult?> ShowEditAccountAsync(MailAccount account, IReadOnlyList<MailFolder> folders)
    {
        var owner = ActiveWindow;
        if (owner is null)
        {
            return null;
        }

        var viewModel = services.GetRequiredService<EditAccountViewModel>();
        viewModel.Load(account, folders);
        var window = new EditAccountWindow { DataContext = viewModel };
        viewModel.CloseRequested += (_, result) => window.Close(result);

        // Closing through the title bar must stop a running verification just like the Cancel button.
        window.Closed += (_, _) => viewModel.CancelPendingSave();
        return await window.ShowDialog<UpdateAccountResult?>(owner);
    }

    /// <inheritdoc />
    public Task ShowSettingsAsync()
    {
        return ShowSettingsAsync(Lifetime?.MainWindow);
    }

    /// <inheritdoc />
    public Task ShowAboutAsync()
    {
        return ShowSettingsAsync(Lifetime?.MainWindow, showAbout: true);
    }

    /// <summary>
    /// Shows the settings window: as a dialog of the main window when that is on screen, otherwise on its own, so the
    /// tray menu does not have to bring up the main window. An open settings window is brought to the front instead of
    /// opening a second one.
    /// </summary>
    /// <param name="mainWindow">The main window, if there is one.</param>
    /// <param name="showAbout">Whether the about page is to be shown instead of the page that was shown last.</param>
    /// <returns>A task that completes when the window has been closed, or at once when it was already open.</returns>
    internal async Task ShowSettingsAsync(Window? mainWindow, bool showAbout = false)
    {
        if (_settingsWindow is { } open)
        {
            if (open.WindowState == WindowState.Minimized)
            {
                open.WindowState = WindowState.Normal;
            }

            if (showAbout)
            {
                open.ShowAboutPage();
            }

            open.Activate();
            return;
        }

        var viewModel = services.GetRequiredService<SettingsViewModel>();
        var window = new SettingsWindow { DataContext = viewModel };
        if (showAbout)
        {
            window.ShowAboutPage();
        }
        else
        {
            window.RestoreLastPage();
        }

        viewModel.CloseRequested += (_, _) => window.Close();
        _settingsWindow = window;
        try
        {
            await ShowOverOrAloneAsync(window, mainWindow);
        }
        finally
        {
            _settingsWindow = null;
            viewModel.Detach();
        }
    }

    /// <inheritdoc />
    public async Task ShowLabelManagerAsync()
    {
        var owner = ActiveWindow;
        if (owner is null)
        {
            return;
        }

        var viewModel = services.GetRequiredService<LabelManagerViewModel>();
        var window = new LabelManagerWindow { DataContext = viewModel };
        viewModel.CloseRequested += (_, _) => window.Close();
        await viewModel.InitializeAsync();
        await window.ShowDialog(owner);
    }

    /// <inheritdoc />
    public async Task<LabelEdit?> ShowEditLabelAsync(string name, string? color)
    {
        var owner = ActiveWindow;
        if (owner is null)
        {
            return null;
        }

        var viewModel = new EditLabelViewModel(services.GetRequiredService<ILocalizer>(), name, color);
        var window = new EditLabelWindow { DataContext = viewModel };
        viewModel.CloseRequested += (_, _) => window.Close();
        await window.ShowDialog(owner);
        return viewModel.Result;
    }

    /// <inheritdoc />
    public async Task<bool> ShowAiProfileAsync(Guid? profileId)
    {
        var owner = ActiveWindow;
        if (owner is null)
        {
            return false;
        }

        var viewModel = new AiProfileViewModel(
            services.GetRequiredService<IAiSettings>(),
            services.GetRequiredService<IRequestDispatcher>(),
            this,
            services.GetRequiredService<ILocalizer>(),
            profileId);
        var window = new AiProfileWindow { DataContext = viewModel };
        viewModel.CloseRequested += (_, _) => window.Close();

        // A running test must stop however the window is closed.
        window.Closed += (_, _) => viewModel.Detach();
        await window.ShowDialog(owner);
        return viewModel.IsSaved;
    }

    /// <inheritdoc />
    public async Task<bool> ShowClassifyAsync(IReadOnlyList<MailMessage> messages, IReadOnlyList<Swiftlet.Domain.Labels.Label> labels)
    {
        var owner = ActiveWindow;
        if (owner is null)
        {
            return false;
        }

        using var viewModel = new ClassifyViewModel(
            services.GetRequiredService<IRequestDispatcher>(),
            services.GetRequiredService<ILocalizer>(),
            messages,
            labels,
            services.GetService<ILogger<ClassifyViewModel>>(),
            services.GetService<AiActivityTracker>());
        var window = new ClassifyWindow { DataContext = viewModel };
        viewModel.CloseRequested += (_, _) => window.Close();
        window.Opened += (_, _) => viewModel.Start();
        await window.ShowDialog(owner);

        // Also true when the window was closed from the title bar after a partly failed apply.
        return viewModel.HasChanges;
    }

    /// <inheritdoc />
    public async Task<ContactsResult?> ShowContactsAsync(ContactsRequest? request)
    {
        var owner = ActiveWindow;
        if (owner is null)
        {
            return null;
        }

        var viewModel = services.GetRequiredService<ContactsViewModel>();
        var window = new ContactsWindow { DataContext = viewModel };
        viewModel.CloseRequested += (_, result) => window.Close(result);
        await viewModel.InitializeAsync(request);
        return await window.ShowDialog<ContactsResult?>(owner);
    }

    /// <inheritdoc />
    public async Task<string?> PickContactFileAsync()
    {
        var window = ActiveWindow;
        if (window is null)
        {
            return null;
        }

        var localizer = services.GetRequiredService<ILocalizer>();
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            FileTypeFilter = [new FilePickerFileType(localizer["Contacts_FileType"]) { Patterns = ["*.vcf", "*.csv"] }],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    /// <inheritdoc />
    public bool HasUnsavedWorkWindows => Lifetime?.Windows.Any(w => w is ComposeWindow or ContactsWindow) == true;

    /// <inheritdoc />
    public Task ShowUpdateAsync()
    {
        // The settings window, whose "About" page leads here, is in front of the main window while it is open.
        return ShowUpdateAsync((Window?)_settingsWindow ?? Lifetime?.MainWindow);
    }

    /// <summary>
    /// Shows the update window, or brings the open one to the front.
    /// </summary>
    /// <param name="owner">The window to be a dialog of while it is on screen.</param>
    /// <returns>A task that completes when the window has closed.</returns>
    internal async Task ShowUpdateAsync(Window? owner)
    {
        if (_updateWindow is { } open)
        {
            if (open.WindowState == WindowState.Minimized)
            {
                open.WindowState = WindowState.Normal;
            }

            open.Activate();
            return;
        }

        var updates = services.GetRequiredService<IUpdateService>();
        if (updates.Available is not { } available)
        {
            return;
        }

        var viewModel = new UpdateViewModel(
            updates,
            available,
            AppVersion.Display,
            services.GetRequiredService<ILocalizer>(),
            services.GetService<ILogger<UpdateViewModel>>());
        var window = new UpdateWindow { DataContext = viewModel };
        viewModel.CloseRequested += (_, _) => window.Close();
        window.Closed += (_, _) => viewModel.Detach();
        _updateWindow = window;
        try
        {
            await ShowOverOrAloneAsync(window, owner);
        }
        finally
        {
            _updateWindow = null;
        }
    }

    /// <summary>
    /// Shows a window as a dialog of another one, or on its own when that one is not on screen.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <param name="owner">The possible owner.</param>
    /// <returns>A task that completes when the window has closed.</returns>
    private static async Task ShowOverOrAloneAsync(Window window, Window? owner)
    {
        // A dialog of a hidden or minimized window would stay out of sight with it.
        if (owner is { IsVisible: true, WindowState: not WindowState.Minimized })
        {
            await window.ShowDialog(owner);
            return;
        }

        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        window.Show();
        window.Activate();
        await closed.Task;
    }

    /// <inheritdoc />
    public void ShowMessage(MessageWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        if (Lifetime?.Windows.OfType<MessageWindow>().FirstOrDefault(w => ReferenceEquals(w.DataContext, viewModel)) is { } open)
        {
            if (open.WindowState == WindowState.Minimized)
            {
                open.WindowState = WindowState.Maximized;
            }

            open.Activate();
            return;
        }

        // Not owned by the main window, so it stays usable while that one is hidden in the tray.
        new MessageWindow { DataContext = viewModel }.Show();
    }

    /// <inheritdoc />
    public async Task ShowComposeAsync(IReadOnlyList<MailAccount> accounts, ComposeRequest request)
    {
        if (request.Draft is { } pendingDraft && _pendingSaves.Any(p => p.DraftId == pendingDraft.Id))
        {
            // The window closed a moment ago and its newer version is still being stored; the list shows it once that is done.
            return;
        }

        if (request.Draft is { } draft && OpenDraftWindow(draft.Id) is { } open)
        {
            // Two windows on one draft would overwrite each other.
            if (open.WindowState == WindowState.Minimized)
            {
                open.WindowState = WindowState.Normal;
            }

            open.Activate();
            return;
        }

        var viewModel = new ComposeViewModel(
            services.GetRequiredService<IRequestDispatcher>(),
            this,
            services.GetRequiredService<ILocalizer>(),
            accounts,
            request,
            services.GetService<ILogger<ComposeViewModel>>(),
            ContactNameOrder.ToNameOrder(services.GetService<IAppSettings>()?.ContactNameOrder),
            services.GetService<IAiSettings>());
        var window = new ComposeWindow { DataContext = viewModel };
        viewModel.CloseRequested += (_, _) => window.Close();
        // The draft is uploaded after the window is gone, so the list of local drafts is refreshed once more then.
        viewModel.DraftFlushCompleted += (_, saved) =>
        {
            ComposeClosed?.Invoke(this, EventArgs.Empty);
            if (!saved)
            {
                DraftSaveFailed?.Invoke(this, EventArgs.Empty);
            }
        };
        window.Closed += (_, _) =>
        {
            viewModel.Assist?.Dispose();
            if (viewModel.BackgroundFlush is { } flush)
            {
                TrackPendingSave(viewModel.LocalDraftId, flush);
            }

            ComposeClosed?.Invoke(this, EventArgs.Empty);
        };
        window.Show();
        await viewModel.InitializeAsync();
    }

    /// <inheritdoc />
    public bool IsLocalDraftOpen(Guid id)
    {
        // A draft still being stored counts as open: deleting it now would be undone by the save.
        return OpenDraftWindow(id) is not null || _pendingSaves.Any(p => p.DraftId == id);
    }

    /// <inheritdoc />
    public bool HasPendingDraftSaves => _pendingSaves.Count > 0;

    /// <inheritdoc />
    public async Task WaitForPendingDraftSavesAsync(TimeSpan timeout)
    {
        var all = _pendingSaves.Select(p => p.Save).ToArray();
        if (all.Length > 0)
        {
            try
            {
                await Task.WhenAll(all).WaitAsync(timeout);
            }
            catch (TimeoutException)
            {
                // The time is up: whatever is still uploading is given up when the process ends.
            }
        }
    }

    /// <summary>
    /// Remembers a draft save that goes on after its window closed, until it is over. Called on the UI thread.
    /// </summary>
    /// <param name="draftId">The local draft the window wrote, if it had one.</param>
    /// <param name="save">The running save.</param>
    private void TrackPendingSave(Guid? draftId, Task save)
    {
        if (save.IsCompleted)
        {
            return;
        }

        var entry = (DraftId: draftId, Save: save);
        _pendingSaves.Add(entry);
        _ = save.ContinueWith(
            _ => Avalonia.Threading.Dispatcher.UIThread.Post(() => _pendingSaves.Remove(entry)),
            TaskScheduler.Default);
    }

    /// <summary>
    /// The draft saves that are still running after their compose window closed.
    /// </summary>
    private readonly List<(Guid? DraftId, Task Save)> _pendingSaves = [];

    /// <summary>
    /// Finds the compose window that writes a local draft.
    /// </summary>
    /// <param name="id">The identifier of the local draft.</param>
    /// <returns>The window, or <see langword="null"/> if none is open on it.</returns>
    private static ComposeWindow? OpenDraftWindow(Guid id)
    {
        return Lifetime?.Windows.OfType<ComposeWindow>().FirstOrDefault(w => (w.DataContext as ComposeViewModel)?.LocalDraftId == id);
    }

    /// <inheritdoc />
    public event EventHandler? ComposeClosed;

    /// <inheritdoc />
    public event EventHandler? DraftSaveFailed;

    /// <inheritdoc />
    public async Task<string?> PickSavePathAsync(string suggestedFileName)
    {
        var window = ActiveWindow;
        if (window is null)
        {
            return null;
        }

        var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = suggestedFileName,
        });
        return file?.TryGetLocalPath();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> PickFilesAsync()
    {
        var window = ActiveWindow;
        if (window is null)
        {
            return [];
        }

        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = true });
        return [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    /// <inheritdoc />
    public void ShowHtmlInBrowser(string html)
    {
        var path = services.GetRequiredService<HtmlPreviewStore>().Write(html);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    /// <inheritdoc />
    public async Task CopyTextAsync(string text)
    {
        if (ActiveWindow?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }

    /// <inheritdoc />
    public async Task<bool> OpenAttachmentAsync(string fileName, ReadOnlyMemory<byte> content)
    {
        var window = ActiveWindow;
        if (window is null)
        {
            return false;
        }

        var path = await services.GetRequiredService<HtmlPreviewStore>().WriteAttachmentAsync(fileName, content);
        return await window.Launcher.LaunchFileInfoAsync(new FileInfo(path));
    }

    /// <inheritdoc />
    public async Task<bool> OpenFolderAsync(string path)
    {
        var window = ActiveWindow ?? _settingsWindow;
        var directory = new DirectoryInfo(path);
        if (window is null || !directory.Exists)
        {
            return false;
        }

        return await window.Launcher.LaunchDirectoryInfoAsync(directory);
    }
}
