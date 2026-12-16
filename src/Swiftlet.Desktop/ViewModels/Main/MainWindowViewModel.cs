using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Swiftlet.Application.Abstractions;
using Swiftlet.Application.Contacts;
using Swiftlet.Application.Labels;
using Swiftlet.Application.Logging;
using Swiftlet.Application.Messages;
using Swiftlet.Application.Queries;
using Swiftlet.Application.Sending;
using Swiftlet.Application.Sync;
using Swiftlet.Desktop.Formatting;
using Swiftlet.Desktop.Localization;
using Swiftlet.Desktop.Services;
using Swiftlet.Desktop.Settings;
using Swiftlet.Desktop.ViewModels.Ai;
using Swiftlet.Desktop.ViewModels.Compose;
using Swiftlet.Domain.Accounts;
using Swiftlet.Domain.Folders;
using Swiftlet.Domain.Labels;
using Swiftlet.Domain.Messages;
using AccountCommands = Swiftlet.Application.Accounts;

namespace Swiftlet.Desktop.ViewModels.Main;

/// <summary>
/// The view model of the main three-pane window: folder tree, message list and reading pane.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    /// <summary>
    /// The number of messages loaded per page of a folder, unified inbox, label or search view.
    /// </summary>
    private const int PageSize = 50;

    /// <summary>
    /// How many announced messages are kept for the tray; the list shows one page, so more could not be located anyway.
    /// </summary>
    private const int MaxRememberedArrivals = PageSize;

    /// <summary>
    /// How long after checking a folder against the server opening it again does not check it again.
    /// </summary>
    private static readonly TimeSpan FolderCheckInterval = TimeSpan.FromSeconds(30);

    /// <summary>
    /// When each folder was last checked against the server because the user opened it.
    /// </summary>
    private readonly Dictionary<Guid, DateTimeOffset> _folderChecks = [];

    /// <summary>
    /// The unread counts being read.
    /// </summary>
    private Task _unreadTask = Task.CompletedTask;

    /// <summary>
    /// Numbers the unread count requests of each account, so an answer that was overtaken is discarded.
    /// </summary>
    private readonly Dictionary<Guid, int> _unreadVersions = [];

    /// <summary>
    /// Whether the label counts are being read; guarded by <see cref="_labelStatsGate"/>.
    /// </summary>
    private bool _labelStatsRunning;

    /// <summary>
    /// Whether another read of the label counts was asked for while one was running; guarded by <see cref="_labelStatsGate"/>.
    /// </summary>
    private bool _labelStatsAgain;

    /// <summary>
    /// Guards the flags of the label count refresh, which may be asked for from any thread.
    /// </summary>
    private readonly object _labelStatsGate = new();

    /// <summary>
    /// The clock that spaces out folder checks.
    /// </summary>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// The folder checks started by opening folders.
    /// </summary>
    private Task _folderCheckTask = Task.CompletedTask;

    /// <summary>
    /// The folders whose check is running now; only touched on the UI thread.
    /// </summary>
    private readonly HashSet<Guid> _foldersBeingChecked = [];

    /// <summary>
    /// The request dispatcher.
    /// </summary>
    private readonly IRequestDispatcher _dispatcher;

    /// <summary>
    /// The dialog service.
    /// </summary>
    private readonly IDialogService _dialogs;

    /// <summary>
    /// The address book whose names the messages show.
    /// </summary>
    private readonly IContactDirectory _contacts;

    /// <summary>
    /// What the menus of the addresses in the reading pane do.
    /// </summary>
    private readonly MessageAddressActions _addressActions;

    /// <summary>
    /// The localizer.
    /// </summary>
    private readonly ILocalizer _localizer;

    /// <summary>
    /// The accounts last loaded, used to populate compose windows.
    /// </summary>
    private IReadOnlyList<MailAccount> _accounts = [];

    /// <summary>
    /// The labels last loaded, offered in the per-message label menu.
    /// </summary>
    private IReadOnlyList<Label> _labels = [];

    /// <summary>
    /// Whether a new label order is being saved; <see cref="ReloadLabelsAsync"/> waits, because it would read the old
    /// order and put it back on screen.
    /// </summary>
    private bool _labelReorderRunning;

    /// <summary>
    /// The "Labels" section of the tree, which holds every label; <see langword="null"/> while there are no labels.
    /// </summary>
    private LabelSectionNodeViewModel? _labelSection;

    /// <summary>
    /// Remembers the folded parts of the sidebar tree; <see langword="null"/> when nothing is remembered.
    /// </summary>
    private readonly ISidebarTreeState? _sidebarTreeState;

    /// <summary>
    /// Incremented for every message list load so slower, outdated loads can be discarded.
    /// </summary>
    private int _loadVersion;

    /// <summary>
    /// Cancels the running search query when another search or list load replaces it, so the database stops working for
    /// results nobody will see.
    /// </summary>
    private CancellationTokenSource? _searchCancellation;

    /// <summary>
    /// The search that was started last and not replaced since, whether or not its results are shown yet; the delayed
    /// search compares with it, so what is typed while a search runs is not mistaken for what the list shows.
    /// </summary>
    private MessageSearchCriteria? _requestedSearch;

    /// <summary>
    /// The number of long-running operations in progress.
    /// </summary>
    private int _busyCount;

    /// <summary>
    /// The most recent message list load.
    /// </summary>
    private Task _loadTask = Task.CompletedTask;

    /// <summary>
    /// The criteria of the search results currently listed, or <see langword="null"/> when a folder, unified inbox or label view is shown.
    /// </summary>
    private MessageSearchCriteria? _shownSearch;

    /// <summary>
    /// Whether the local database may hold more messages for the current view than the ones listed.
    /// </summary>
    private bool _hasMore;

    /// <summary>
    /// Whether a next page is being loaded, so repeated scroll events do not request it twice.
    /// </summary>
    private bool _isLoadingMore;

    /// <summary>
    /// The message a right-click is about to select, if any.
    /// </summary>
    private MessageItemViewModel? _contextSelection;

    /// <summary>
    /// The selected message when a right-click selected it and it has not been clicked since; a click marks it read.
    /// </summary>
    private MessageItemViewModel? _unopenedMessage;

    /// <summary>
    /// The most recent selection side effect (marking as read).
    /// </summary>
    private Task _selectionTask = Task.CompletedTask;

    /// <summary>
    /// The saved rules that allow remote images for senders.
    /// </summary>
    private readonly IRemoteImageRules _remoteImageRules;

    /// <summary>
    /// The sync notifications.
    /// </summary>
    private readonly ISyncEvents _syncEvents;

    /// <summary>
    /// Marshals sync-triggered refreshes to the UI thread.
    /// </summary>
    private readonly IUiThread _uiThread;

    /// <summary>
    /// Guards the coalescing flags, which are touched from background threads.
    /// </summary>
    private readonly Lock _refreshGate = new();

    /// <summary>
    /// Whether a sync-triggered refresh is scheduled or running.
    /// </summary>
    private bool _syncRefreshRunning;

    /// <summary>
    /// Whether another sync arrived while a refresh was running.
    /// </summary>
    private bool _syncRefreshPending;

    /// <summary>
    /// Guards <see cref="_arrivals"/>, which new mail notifications fill from background threads.
    /// </summary>
    private readonly Lock _arrivalGate = new();

    /// <summary>
    /// The new messages announced since the window last showed them, in arrival order.
    /// </summary>
    private readonly List<NewMailSummary> _arrivals = [];

    /// <summary>
    /// Whether the view model was disposed.
    /// </summary>
    private bool _disposed;

    /// <summary>
    /// The logger.
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// Edits and deletes the labels and groups of the tree.
    /// </summary>
    private readonly LabelEditor _labelEditor;

    /// <summary>
    /// The theme HTML bodies follow; <see langword="null"/> when there is none.
    /// </summary>
    private readonly IColorModeSource? _colorMode;

    /// <summary>
    /// The user settings; <see langword="null"/> when there are none.
    /// </summary>
    private readonly IAppSettings? _settings;

    /// <summary>
    /// Initializes a new instance of the <see cref="MainWindowViewModel"/> class.
    /// </summary>
    /// <param name="dispatcher">The request dispatcher.</param>
    /// <param name="dialogs">The dialog service.</param>
    /// <param name="localizer">The localizer.</param>
    /// <param name="syncEvents">The sync notifications that trigger a refresh.</param>
    /// <param name="uiThread">The UI thread marshaller.</param>
    /// <param name="remoteImageRules">The saved rules that allow remote images for senders.</param>
    /// <param name="logger">The logger; optional.</param>
    /// <param name="timeProvider">The clock; optional.</param>
    /// <param name="contacts">The address book names are taken from; optional.</param>
    /// <param name="aiAssist">The AI panel of the reading pane; optional.</param>
    /// <param name="colorMode">The theme HTML bodies follow; optional, light without one.</param>
    /// <param name="sidebarTreeState">Where the folded parts of the sidebar tree are remembered; optional, nothing is remembered without one.</param>
    /// <param name="settings">The user settings; optional, every deletion is confirmed without them.</param>
    /// <param name="aiActivity">The running AI operations, shown in the status line; optional.</param>
    public MainWindowViewModel(
        IRequestDispatcher dispatcher,
        IDialogService dialogs,
        ILocalizer localizer,
        ISyncEvents syncEvents,
        IUiThread uiThread,
        IRemoteImageRules remoteImageRules,
        ILogger<MainWindowViewModel>? logger = null,
        TimeProvider? timeProvider = null,
        IContactDirectory? contacts = null,
        AiAssistViewModel? aiAssist = null,
        IColorModeSource? colorMode = null,
        ISidebarTreeState? sidebarTreeState = null,
        IAppSettings? settings = null,
        AiActivityTracker? aiActivity = null)
    {
        _settings = settings;
        _aiActivity = aiActivity;
        _sidebarTreeState = sidebarTreeState;
        AiAssist = aiAssist;
        _colorMode = colorMode;
        _colorMode?.Changed += OnColorModeChanged;
        _contacts = contacts ?? new ContactDirectory(dispatcher);
        _addressActions = new MessageAddressActions(
            (name, address) => ShowContactsAsync(new ContactsRequest(name, address)),
            (accountId, to) => ComposeToAsync(accountId, to),
            dialogs.CopyTextAsync,
            ShowCorrespondenceOfAsync);
        _logger = logger ?? NullLogger<MainWindowViewModel>.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        Filter = new SearchFilterViewModel(_timeProvider);
        _remoteImageRules = remoteImageRules;
        _syncEvents = syncEvents;
        _uiThread = uiThread;
        _dispatcher = dispatcher;
        _dialogs = dialogs;
        _localizer = localizer;
        _labelEditor = new LabelEditor(dispatcher, dialogs, localizer, _logger);
        SearchText = string.Empty;
        StatusText = string.Empty;
        UnifiedInbox = new UnifiedInboxNodeViewModel(localizer)
        {
            IsExpanded = _sidebarTreeState?.IsUnifiedInboxCollapsed != true,
        };

        // Subscribed after the stored state is applied, so loading it does not write it back.
        UnifiedInbox.PropertyChanged += OnUnifiedInboxPropertyChanged;
        TreeRoots.Add(UnifiedInbox);
        LocalDraftsNode = new LocalDraftsNodeViewModel(localizer);
        dialogs.ComposeClosed += OnComposeClosed;
        dialogs.DraftSaveFailed += OnDraftSaveFailed;
        localizer.LanguageChanged += (_, _) => RefreshLanguage();
        _syncEvents.AccountSynced += OnAccountSynced;
        _syncEvents.BackfillProgressed += OnBackfillProgressed;
        _syncEvents.DeletionProgressed += OnDeletionProgressed;
        _syncEvents.MessageSent += OnMessageSent;
        _syncEvents.SyncStatusChanged += OnSyncStatusChanged;
        _syncEvents.NewMailArrived += OnNewMailArrived;
        _syncEvents.AutoClassifyProgressed += OnAutoClassifyProgressed;
        if (_aiActivity is not null)
        {
            _aiActivity.Changed += OnAiActivityChanged;
        }

        _contacts.NamesChanged += OnContactNamesChanged;
        SelectedMessages.CollectionChanged += (_, _) =>
        {
            DeleteSelectedCommand.NotifyCanExecuteChanged();
            ArchiveSelectedCommand.NotifyCanExecuteChanged();
            ClassifySelectedCommand.NotifyCanExecuteChanged();
            MarkSelectedUnreadCommand.NotifyCanExecuteChanged();
        };
    }

    /// <summary>
    /// Gets the AI panel of the reading pane, or <see langword="null"/> when there is none.
    /// </summary>
    public AiAssistViewModel? AiAssist { get; }

    /// <summary>
    /// The running AI operations, if anything listens.
    /// </summary>
    private readonly AiActivityTracker? _aiActivity;

    /// <summary>
    /// The entry of the running automatic classification batch.
    /// </summary>
    private AiActivityTracker.Activity? _autoClassifyActivity;

    /// <summary>
    /// Stops reacting to sync notifications.
    /// </summary>
    public void Dispose()
    {
        lock (_refreshGate)
        {
            _disposed = true;
        }

        Interlocked.Exchange(ref _searchCancellation, null)?.Cancel();
        _dialogs.ComposeClosed -= OnComposeClosed;
        _dialogs.DraftSaveFailed -= OnDraftSaveFailed;
        _syncEvents.AccountSynced -= OnAccountSynced;
        _syncEvents.BackfillProgressed -= OnBackfillProgressed;
        _syncEvents.DeletionProgressed -= OnDeletionProgressed;
        _syncEvents.MessageSent -= OnMessageSent;
        _syncEvents.SyncStatusChanged -= OnSyncStatusChanged;
        _syncEvents.NewMailArrived -= OnNewMailArrived;
        _syncEvents.AutoClassifyProgressed -= OnAutoClassifyProgressed;
        if (_aiActivity is not null)
        {
            _aiActivity.Changed -= OnAiActivityChanged;
        }

        lock (_refreshGate)
        {
            _autoClassifyActivity?.Dispose();
            _autoClassifyActivity = null;
        }

        _contacts.NamesChanged -= OnContactNamesChanged;
        _colorMode?.Changed -= OnColorModeChanged;
        _labelGate.Dispose();
        AiAssist?.Dispose();
        foreach (var window in _messageWindows.Values)
        {
            window.AiAssist?.Dispose();
        }
    }

    /// <summary>
    /// Remembers newly arrived messages, so the tray can lead the user to them; may be called from any thread.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnNewMailArrived(object? sender, NewMailEventArgs e)
    {
        lock (_arrivalGate)
        {
            foreach (var message in e.Messages.Where(m => _arrivals.All(a => a.MessageId != m.MessageId)))
            {
                _arrivals.Add(message);
            }

            // Mail nobody looked at for a long time is not worth stepping through one by one.
            if (_arrivals.Count > MaxRememberedArrivals)
            {
                _arrivals.RemoveRange(0, _arrivals.Count - MaxRememberedArrivals);
            }
        }
    }

    /// <summary>
    /// Takes the messages announced since the last call, newest first.
    /// </summary>
    /// <returns>The message identifiers.</returns>
    private List<Guid> TakeArrivals()
    {
        lock (_arrivalGate)
        {
            var ids = _arrivals.OrderByDescending(a => a.SentAt).Select(a => a.MessageId).ToList();
            _arrivals.Clear();
            return ids;
        }
    }

    /// <summary>
    /// Lists the automatic classification of a batch in the status line while it runs; may be called from any thread.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnAutoClassifyProgressed(object? sender, AutoClassifyProgressEventArgs e)
    {
        if (_aiActivity is null)
        {
            return;
        }

        // May come from the worker's thread; the batches never overlap, but the field is read at disposal too.
        lock (_refreshGate)
        {
            if (_disposed)
            {
                return;
            }

            _autoClassifyActivity?.Dispose();
            _autoClassifyActivity = e.Finished ? null : _aiActivity.Begin(AiActivityKind.AutoClassification, e.Total);
        }
    }

    /// <summary>
    /// Shows what the AI operations do, on the UI thread.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnAiActivityChanged(object? sender, EventArgs e)
    {
        _ = ObserveAsync(_uiThread.InvokeAsync(() =>
        {
            AiStatusText = _aiActivity?.Text ?? string.Empty;
            return Task.CompletedTask;
        }));
    }

    /// <summary>
    /// Updates the account page when a sync of the shown account starts or ends; may be called from any thread.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnSyncStatusChanged(object? sender, SyncStatusChangedEventArgs e)
    {
        lock (_refreshGate)
        {
            if (_disposed)
            {
                return;
            }
        }

        _ = ObserveAsync(_uiThread.InvokeAsync(async () =>
        {
            if (AccountPage is { } page && page.Node.Account.Id == e.AccountId)
            {
                await GuardedAsync("Error_AccountPage", () => LoadSyncStatusAsync(page));
            }
        }));
    }

    /// <summary>
    /// Synchronizes the Sent folder of an account that just sent a message, so the copy shows without waiting; may be called from any thread.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnMessageSent(object? sender, MessageSentEventArgs e)
    {
        lock (_refreshGate)
        {
            if (_disposed)
            {
                return;
            }
        }

        _ = ObserveAsync(_uiThread.InvokeAsync(() =>
        {
            var sentFolders = Accounts
                .Where(a => a.Account.Id == e.AccountId)
                .SelectMany(a => a.Folders)
                .Where(f => f.Folder.Role == FolderRole.Sent);
            foreach (var node in sentFolders)
            {
                // The folder changed just now, so an earlier check does not count.
                StartFolderCheck(node.Folder);
            }

            return Task.CompletedTask;
        }));
    }

    /// <summary>
    /// Shows how the background deletion and moving are doing and reloads the view when a run ends or messages come back; may be called from any thread.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnDeletionProgressed(object? sender, DeletionProgressEventArgs e)
    {
        lock (_refreshGate)
        {
            if (_disposed)
            {
                return;
            }
        }

        _ = ObserveAsync(_uiThread.InvokeAsync(() =>
        {
            if (e.Error is { } error)
            {
                var failure = e.WillRetry ? _localizer["Status_DeleteRetrying"] : _localizer["Error_DeleteRejected"];
                StatusText = _localizer.Format("Error_Format", failure, error);
            }
            else if (e.Finished)
            {
                StatusText = _localizer.Format("Status_DeleteDone", e.Deleted);
            }
            else
            {
                StatusText = _localizer.Format("Status_Deleting", e.Deleted, e.Remaining);
            }

            // Moved messages appear in their new folder and refused ones come back, so the view is reloaded; a finished batch
            // already changed the cache, so it does not wait for the whole run.
            if (e.Finished || (e.Error is not null && !e.WillRetry) || (e.Error is null && e.Deleted > 0))
            {
                ScheduleRefresh();
            }

            if (e.FolderToCheckId is { } folderId)
            {
                // The moved messages could not join the cached folder, so it is synchronized now instead of at the next timer.
                var node = Accounts
                    .Where(a => a.Account.Id == e.AccountId)
                    .SelectMany(a => a.Folders)
                    .FirstOrDefault(f => f.Folder.Id == folderId);
                if (node is not null && !_foldersBeingChecked.Contains(folderId))
                {
                    // A check already running will see the moved messages too, so later batches do not open more connections.
                    StartFolderCheck(node.Folder);
                }
            }

            return Task.CompletedTask;
        }));
    }

    /// <summary>
    /// Shows how far the background history download has come; may be called from any thread.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnBackfillProgressed(object? sender, BackfillProgressEventArgs e)
    {
        lock (_refreshGate)
        {
            if (_disposed)
            {
                return;
            }
        }

        // Every stored message raises an event, so only the newest one waits for the UI thread: events arriving
        // before it runs replace it instead of queueing one status update each.
        lock (_refreshGate)
        {
            _latestBackfill = e;
            if (_backfillStatusQueued)
            {
                return;
            }

            _backfillStatusQueued = true;
        }

        _ = ObserveBackfillStatusAsync(_uiThread.InvokeAsync(() =>
        {
            BackfillProgressEventArgs latest;
            lock (_refreshGate)
            {
                latest = _latestBackfill!;
                _backfillStatusQueued = false;
            }

            if (latest.Finished)
            {
                StatusText = _localizer.Format("Status_HistoryDone", latest.Downloaded);
            }
            else if (latest.FolderName is { } folderName)
            {
                // Name the account and folder and how many messages of the folder are still to come, so the user can see the download move.
                var account = _accounts.FirstOrDefault(a => a.Id == latest.AccountId)?.EmailAddress ?? string.Empty;
                StatusText = _localizer.Format("Status_HistoryDownloadingFolder", latest.Downloaded, account, folderName, latest.Remaining);
            }
            else
            {
                StatusText = _localizer.Format("Status_HistoryDownloading", latest.Downloaded);
            }

            return Task.CompletedTask;
        }));
    }

    /// <summary>
    /// Waits for a queued backfill status update. If the UI thread could not run it, the queued mark is cleared, so the
    /// next progress report is delivered instead of being swallowed for the rest of the run.
    /// </summary>
    /// <param name="task">The marshalled update.</param>
    /// <returns>A task that completes when the update has run or failed.</returns>
    private async Task ObserveBackfillStatusAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The UI boundary of a background notification: the next report retries.
            lock (_refreshGate)
            {
                _backfillStatusQueued = false;
            }
        }
    }

    /// <summary>
    /// The newest backfill progress that has not been shown yet; guarded by <see cref="_refreshGate"/>.
    /// </summary>
    private BackfillProgressEventArgs? _latestBackfill;

    /// <summary>
    /// Whether a status update for <see cref="_latestBackfill"/> is waiting for the UI thread; guarded by <see cref="_refreshGate"/>.
    /// </summary>
    private bool _backfillStatusQueued;

    /// <summary>
    /// Refreshes the view after an account was synchronized; may be called from any thread.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnAccountSynced(object? sender, AccountSyncedEventArgs e)
    {
        ScheduleRefresh();
    }

    /// <summary>
    /// Reloads the view and the unread counts after cached messages were changed outside this window, for example in the
    /// new mail pop-up. Refreshes are coalesced with those following a sync.
    /// </summary>
    public void RefreshAfterLocalChange()
    {
        ScheduleRefresh();
    }

    /// <summary>
    /// Schedules a coalesced refresh on the UI thread; may be called from any thread. Refreshes never overlap, so the
    /// periodic timer and sync events share this entry point.
    /// </summary>
    public void ScheduleRefresh()
    {
        lock (_refreshGate)
        {
            if (_disposed)
            {
                return;
            }

            if (_syncRefreshRunning)
            {
                _syncRefreshPending = true;
                return;
            }

            _syncRefreshRunning = true;
        }

        _ = ObserveAsync(_uiThread.InvokeAsync(RunSyncRefreshesAsync));
    }

    /// <summary>
    /// Refreshes, then once more if syncs arrived meanwhile; never overlaps and never runs more than one follow-up.
    /// </summary>
    /// <returns>A task that completes when no refresh is pending.</returns>
    private async Task RunSyncRefreshesAsync()
    {
        while (true)
        {
            try
            {
                await RefreshAsync();
            }
            catch
            {
                // Release the running flag so later syncs can refresh again, then let the observer handle the failure.
                lock (_refreshGate)
                {
                    _syncRefreshRunning = false;
                    _syncRefreshPending = false;
                }

                throw;
            }

            lock (_refreshGate)
            {
                if (_disposed || !_syncRefreshPending)
                {
                    _syncRefreshRunning = false;
                    return;
                }

                _syncRefreshPending = false;
            }
        }
    }

    /// <summary>
    /// Observes a fire-and-forget task so a failure never goes unobserved or crashes the process.
    /// </summary>
    /// <param name="task">The task to observe.</param>
    /// <returns>A task that completes when the observed task has finished.</returns>
    private async Task ObserveAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // This is the UI boundary of a background notification: RefreshAsync already reports failures, so anything left (e.g. a marshaller error) is dropped and the next sync or timer tick retries.
            lock (_refreshGate)
            {
                _syncRefreshRunning = false;
                _syncRefreshPending = false;
            }
        }
    }

    /// <summary>
    /// Raised after the unread counts shown in the tree, or the accounts they belong to, may have changed.
    /// </summary>
    public event EventHandler? UnreadChanged;

    /// <summary>
    /// Gets the unified inbox node.
    /// </summary>
    public UnifiedInboxNodeViewModel UnifiedInbox { get; }

    /// <summary>
    /// Gets the top-level tree nodes: the unified inbox, then the account nodes, then the label nodes.
    /// </summary>
    public ObservableCollection<object> TreeRoots { get; } = [];

    /// <summary>
    /// Gets the "Labels" section of the tree, which holds every label; <see langword="null"/> while there are no labels.
    /// </summary>
    public LabelSectionNodeViewModel? LabelSection => _labelSection;

    /// <summary>
    /// Gets the label nodes of the tree at every depth, in tree order.
    /// </summary>
    public IEnumerable<LabelNodeViewModel> LabelNodes => _labelSection is null ? [] : LabelTreeBuilder.Labels(_labelSection);

    /// <summary>
    /// Gets the account nodes of the folder tree.
    /// </summary>
    public ObservableCollection<AccountNodeViewModel> Accounts { get; } = [];

    /// <summary>
    /// Gets the messages of the selected folder or search.
    /// </summary>
    public ObservableCollection<MessageItemViewModel> Messages { get; } = [];

    /// <summary>
    /// Gets the messages selected in the list; the list control keeps it up to date.
    /// </summary>
    public ObservableCollection<MessageItemViewModel> SelectedMessages { get; } = [];

    /// <summary>
    /// Gets one checkable entry per existing label for the selected message; empty when no message is selected.
    /// </summary>
    public ObservableCollection<MessageLabelChoiceViewModel> MessageLabelChoices { get; } = [];

    /// <summary>
    /// Gets the folders the selected messages can be moved to, as of the last <see cref="RefreshMoveTargets"/>; empty when
    /// nothing was selected or the selection spanned several accounts.
    /// </summary>
    public ObservableCollection<MoveTargetViewModel> MoveTargets { get; } = [];

    /// <summary>
    /// Gets a value indicating whether the selected messages can be moved to another folder.
    /// </summary>
    public bool CanMove => MoveTargets.Count > 0;

    /// <summary>
    /// Gets the entries of the "Labels" submenu of the message context menu, as of the last <see cref="RefreshLabelTargets"/>:
    /// one per label, then the entry opening the label manager.
    /// </summary>
    public ObservableCollection<LabelTargetViewModel> LabelTargets { get; } = [];

    /// <summary>
    /// Gets a value indicating whether the "Labels" submenu can be used, which needs a selected message.
    /// </summary>
    public bool CanLabel => LabelTargets.Count > 0;

    /// <summary>
    /// Gets the addresses of the selected message that can be added to the contacts, as of the last
    /// <see cref="RefreshContactTargets"/>; empty for a selection of several messages.
    /// </summary>
    public ObservableCollection<ContactTargetViewModel> ContactTargets { get; } = [];

    /// <summary>
    /// Gets a value indicating whether the "add to contacts" menu has entries.
    /// </summary>
    public bool CanAddContact => ContactTargets.Count > 0;

    /// <summary>
    /// Gets the entries of the correspondence menu, one per person of the selected message; filled together with
    /// <see cref="ContactTargets"/>.
    /// </summary>
    public ObservableCollection<ContactTargetViewModel> CorrespondenceTargets { get; } = [];

    /// <summary>
    /// Gets a value indicating whether the correspondence menu has entries.
    /// </summary>
    public bool CanShowCorrespondence => CorrespondenceTargets.Count > 0;

    /// <summary>
    /// Gets or sets the selected tree node: the unified inbox, an account, a folder or a label.
    /// </summary>
    [ObservableProperty]
    public partial object? SelectedNode { get; set; }

    /// <summary>
    /// Gets or sets the information page of the selected account, which takes the place of the message list and the
    /// reading pane; <see langword="null"/> unless an account is selected.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAccountPageShown))]
    [NotifyPropertyChangedFor(nameof(IsInfoPageShown))]
    public partial AccountPageViewModel? AccountPage { get; set; }

    /// <summary>
    /// Gets a value indicating whether the account page is shown.
    /// </summary>
    public bool IsAccountPageShown => AccountPage is not null;

    /// <summary>
    /// Gets or sets the overview page of the "Labels" node, which takes the place of the message list and the reading
    /// pane; <see langword="null"/> unless that node is selected.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLabelsPageShown))]
    [NotifyPropertyChangedFor(nameof(IsInfoPageShown))]
    public partial LabelsPageViewModel? LabelsPage { get; set; }

    /// <summary>
    /// Gets a value indicating whether the labels page is shown.
    /// </summary>
    public bool IsLabelsPageShown => LabelsPage is not null;

    /// <summary>
    /// Gets the "Local drafts" node; it is in the tree only while there are local drafts.
    /// </summary>
    public LocalDraftsNodeViewModel LocalDraftsNode { get; }

    /// <summary>
    /// Gets or sets the page of the "Local drafts" node, which takes the place of the message list and the reading pane;
    /// <see langword="null"/> unless that node is selected.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLocalDraftsPageShown))]
    [NotifyPropertyChangedFor(nameof(IsInfoPageShown))]
    public partial LocalDraftsPageViewModel? LocalDraftsPage { get; set; }

    /// <summary>
    /// Gets a value indicating whether the local drafts page is shown.
    /// </summary>
    public bool IsLocalDraftsPageShown => LocalDraftsPage is not null;

    /// <summary>
    /// Gets a value indicating whether a page replaces the message list and the reading pane: the account, labels or
    /// local drafts page.
    /// </summary>
    public bool IsInfoPageShown => AccountPage is not null || LabelsPage is not null || LocalDraftsPage is not null;

    /// <summary>
    /// Gets or sets the selected message.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReplyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ForwardCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleFlagCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenHtmlCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(ArchiveSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClassifySelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(MarkSelectedUnreadCommand))]
    [NotifyPropertyChangedFor(nameof(IsNoMessageSelected))]
    [NotifyPropertyChangedFor(nameof(ActionMessage))]
    public partial MessageItemViewModel? SelectedMessage { get; set; }

    /// <summary>
    /// Gets or sets the stepper through the new messages the tray led to, or <see langword="null"/> when there is none to step through.
    /// </summary>
    [ObservableProperty]
    public partial NewMailNavigator? NewMail { get; set; }

    /// <summary>
    /// Gets a value indicating whether no message is selected, so the reading pane shows its placeholder.
    /// </summary>
    public bool IsNoMessageSelected => SelectedMessage is null;

    /// <summary>
    /// Gets or sets why the message list has nothing to show.
    /// </summary>
    [ObservableProperty]
    public partial EmptyState ListEmptyState { get; set; }

    /// <summary>
    /// Gets or sets the search text.
    /// </summary>
    [ObservableProperty]
    public partial string SearchText { get; set; }

    /// <summary>
    /// Gets the additional search conditions.
    /// </summary>
    public SearchFilterViewModel Filter { get; }

    /// <summary>
    /// Gets or sets the status line text.
    /// </summary>
    [ObservableProperty]
    public partial string StatusText { get; set; }

    /// <summary>
    /// Gets or sets what the running AI operations do, or an empty text. It is shown beside <see cref="StatusText"/>, which
    /// other actions overwrite.
    /// </summary>
    [ObservableProperty]
    public partial string AiStatusText { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether a long-running operation is in progress.
    /// </summary>
    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>
    /// Loads the accounts and shows the add-account dialog when none are configured.
    /// </summary>
    /// <returns>A task that completes when initialization is done.</returns>
    public async Task InitializeAsync()
    {
        // Loaded first, so the first list already shows the names; messages listed before this are refreshed.
        await ReloadContactNamesAsync();
        await GuardedAsync("Error_LoadAccounts", ReloadAccountsAsync);
        if (Accounts.Count == 0)
        {
            await AddAccountAsync();
        }
    }

    /// <summary>
    /// Waits until pending list loads, selection side effects and folder checks have finished.
    /// </summary>
    /// <returns>A task that completes when the view model is idle.</returns>
    internal async Task WhenIdleAsync()
    {
        await _loadTask;
        await _selectionTask;
        await _folderCheckTask;
        await _unreadTask;
    }

    /// <summary>
    /// Shows the unified inbox, reloaded and without a search, and ends any new mail stepping.
    /// </summary>
    /// <returns><see langword="false"/> when the user chose another node while the list loaded.</returns>
    private async Task<bool> ShowUnifiedInboxAsync()
    {
        NewMail = null;
        if (SelectedNode == UnifiedInbox)
        {
            // Selecting the node again would not reload, so what OnSelectedNodeChanged does is repeated here.
            SearchText = string.Empty;
            Filter.Reset(UnifiedInbox);
            _loadTask = LoadMessagesAsync(UnifiedInbox);
        }
        else
        {
            SelectedNode = UnifiedInbox;
        }

        await _loadTask;
        return SelectedNode == UnifiedInbox;
    }

    /// <summary>
    /// Shows the unified inbox and selects one message in it; used when the pop-up is clicked.
    /// A message that is not among the listed ones (older than the first page) leaves the selection empty.
    /// </summary>
    /// <param name="messageId">The message to select, or <see langword="null"/> to only show the inbox.</param>
    /// <returns>A task that completes when the message is selected.</returns>
    public async Task ShowMessageAsync(Guid? messageId)
    {
        if (!await ShowUnifiedInboxAsync() || messageId is not { } id)
        {
            return;
        }

        SelectedMessage = Messages.FirstOrDefault(m => m.Id == id);
    }

    /// <summary>
    /// Shows the unified inbox and selects the newest message that arrived since the window last led to new mail; when
    /// several arrived, the reading pane offers stepping through exactly those. Used when the tray icon is opened.
    /// </summary>
    /// <returns>A task that completes when the message is selected or the failure is reported.</returns>
    public async Task ShowNewMailAsync()
    {
        var ids = TakeArrivals();
        if (!await ShowUnifiedInboxAsync())
        {
            return;
        }

        _logger.LogInformation("Showing new mail from the tray: {Count} announced", ids.Count);
        var navigator = new NewMailNavigator(
            ids,
            id => Messages.Any(m => m.Id == id),
            id => Messages.Any(m => m.Id == id && m.IsUnread),
            id => SelectedMessage = Messages.FirstOrDefault(m => m.Id == id),
            _localizer);
        if (ids.Count > 1 && navigator.Count > 1)
        {
            // Selecting a message of the set keeps the navigator; selecting any other one drops it.
            NewMail = navigator;
            navigator.ShowFirst();
            return;
        }

        // A single arrival, or none known (unread mail from before the start): the newest unread message is the best guess.
        var target = ids.Count == 1 ? Messages.FirstOrDefault(m => m.Id == ids[0]) : null;
        SelectedMessage = target ?? Messages.FirstOrDefault(m => m.IsUnread);
    }

    /// <summary>
    /// Raised when the main window should come to the front, because something asked for from another window shows in it.
    /// </summary>
    public event EventHandler? ActivationRequested;

    /// <summary>
    /// Raised when messages left the list, so the view can give the keyboard focus back to the list (the focused row was
    /// removed, and without focus the Delete key would do nothing on the next message).
    /// </summary>
    public event EventHandler? MessageListFocusRequested;

    /// <summary>
    /// Raised when the open message context menu no longer has a selection to act on (for example after the last
    /// selected message left a label view), so the view closes it instead of leaving entries that do nothing.
    /// </summary>
    public event EventHandler? MessageMenuCloseRequested;

    /// <summary>
    /// Serializes label changes made from the "Labels" submenu, which stays open and so can be clicked again before the
    /// previous click has been saved.
    /// </summary>
    private readonly SemaphoreSlim _labelGate = new(1, 1);

    /// <summary>
    /// Lists the messages exchanged with the person behind an address.
    /// </summary>
    /// <param name="address">The address.</param>
    /// <returns>A task that completes when the messages are listed or the failure is reported.</returns>
    private async Task ShowCorrespondenceOfAsync(string address)
    {
        IReadOnlyList<string>? addresses = null;
        await GuardedAsync("Error_Search", async () => addresses = await _dispatcher.SendAsync(new GetCorrespondentAddressesQuery(address)));
        if (addresses is not null)
        {
            await ShowCorrespondenceAsync(addresses);
        }
    }

    /// <summary>
    /// Searches every account for the messages from or to any of the addresses, showing the condition so that it can be
    /// refined or cleared.
    /// </summary>
    /// <param name="addresses">The addresses of one person.</param>
    /// <returns>A task that completes when the messages are listed or the failure is reported.</returns>
    private async Task ShowCorrespondenceAsync(IReadOnlyList<string> addresses)
    {
        ActivationRequested?.Invoke(this, EventArgs.Empty);

        // The unified inbox searches all accounts and, unlike an account page, shows the list.
        if (!await ShowUnifiedInboxAsync())
        {
            return;
        }

        Filter.Participants = string.Join(", ", addresses);
        Filter.IsExpanded = true;
        await SearchAsync();
    }

    /// <summary>
    /// Opens the add-account dialog and synchronizes the new account.
    /// Runs concurrently, so a first sync in progress does not block adding the next account.
    /// </summary>
    /// <returns>A task that completes when the dialog and the first sync are done.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task AddAccountAsync()
    {
        var known = _accounts.Select(a => a.Id).ToHashSet();
        if (!await _dialogs.ShowAddAccountAsync())
        {
            return;
        }

        await GuardedAsync("Error_LoadAccounts", ReloadAccountsAsync);
        var added = _accounts.Where(a => !known.Contains(a.Id)).ToList();
        await SyncAccountsAsync(added);
    }

    /// <summary>
    /// Synchronizes every account, whatever is selected; used by the toolbar button and the tray menu.
    /// </summary>
    /// <returns>A task that completes when the sync is done.</returns>
    [RelayCommand]
    private async Task SyncAsync()
    {
        var targets = _accounts.ToList();
        _logger.LogInformation("Manual sync requested for {Accounts}", string.Join(", ", targets.Select(a => a.EmailAddress)));
        await SyncAccountsAsync(targets);
    }

    /// <summary>
    /// Synchronizes a single account; used by the account context menu and the account page.
    /// </summary>
    /// <param name="node">The account node the command was invoked on.</param>
    /// <returns>A task that completes when the sync is done.</returns>
    [RelayCommand]
    private async Task SyncAccountAsync(AccountNodeViewModel? node)
    {
        ArgumentNullException.ThrowIfNull(node);
        _logger.LogInformation("Manual sync requested for {Account}", node.Account.EmailAddress);
        await SyncAccountsAsync([node.Account]);
    }

    /// <summary>
    /// Reloads folders and the current message list without synchronizing with the server.
    /// </summary>
    /// <returns>A task that completes when the refresh is done.</returns>
    [RelayCommand]
    public async Task RefreshAsync()
    {
        await GuardedAsync("Error_Refresh", ReloadAccountsAsync);
        if (EnteredCriteria().IsEmpty)
        {
            _loadTask = LoadMessagesAsync(SelectedNode, keepLoaded: true);
            await _loadTask;
        }
    }

    /// <summary>
    /// Searches the cached messages with the search text and the additional conditions, or restores the folder view when
    /// neither is entered.
    /// </summary>
    /// <returns>A task that completes when the search results are shown.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SearchAsync()
    {
        if (Filter.HasInvalidDateRange)
        {
            // The conditions say what is wrong, so they have to be visible.
            Filter.IsExpanded = true;
            return;
        }

        var criteria = EnteredCriteria();
        if (criteria.IsEmpty)
        {
            _loadTask = LoadMessagesAsync(SelectedNode);
            await _loadTask;
            return;
        }

        var cancellation = ReplaceSearchCancellation();
        _requestedSearch = criteria;

        _logger.LogInformation("Searching ({Length} characters)", criteria.Text.Length);
        var version = ++_loadVersion;
        ListEmptyState = EmptyState.None;
        await GuardedAsync("Error_Search", async () =>
        {
            IReadOnlyList<MailMessage> results;
            try
            {
                results = await FetchPageAsync(SelectedNode, criteria, 0, PageSize, cancellation.Token);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                // A newer search or load replaced this one and owns the list now.
                return;
            }

            if (version != _loadVersion)
            {
                return;
            }

            _shownSearch = criteria;
            _hasMore = results.Count >= PageSize;
            ReplaceMessages(results);
            ShowEmptyState();
            StatusText = _localizer.Format("Status_SearchResults", results.Count);
        });

        if (ReferenceEquals(_searchCancellation, cancellation) && _shownSearch != criteria)
        {
            // It ended without showing its results (it failed, or a deletion made its page outdated) and no newer search
            // or load took over, so the same text has to be able to search again.
            _requestedSearch = null;
        }
    }

    /// <summary>
    /// Cancels the running search query and creates the token source for the next one.
    /// </summary>
    /// <returns>The new token source.</returns>
    private CancellationTokenSource ReplaceSearchCancellation()
    {
        var next = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _searchCancellation, next);
        if (previous is not null)
        {
            // Cancelled before it is disposed: the search that holds its token only reads IsCancellationRequested.
            previous.Cancel();
            previous.Dispose();
        }

        return next;
    }

    /// <summary>
    /// Searches only when the entered text and conditions differ from the search already shown or running; used by the delayed
    /// search while typing, so a search the user already ran (or a programmatic reset of the text) is not repeated.
    /// </summary>
    /// <returns>A task that completes when the list shows the result, or at once when nothing changed.</returns>
    public async Task SearchIfChangedAsync()
    {
        // An invalid range would only pop the conditions open again while the user keeps typing; Enter still shows it.
        var criteria = EnteredCriteria();
        var current = _requestedSearch ?? _shownSearch;
        if (Filter.HasInvalidDateRange || (criteria.IsEmpty ? current is null : criteria == current))
        {
            return;
        }

        await SearchAsync();
    }

    /// <summary>
    /// Removes the additional search conditions and searches again with what is left.
    /// </summary>
    /// <returns>A task that completes when the list shows the result.</returns>
    [RelayCommand]
    private async Task ClearSearchFiltersAsync()
    {
        Filter.Reset(SelectedNode);
        await SearchAsync();
    }

    /// <summary>
    /// Gets the search the entered text and conditions describe.
    /// </summary>
    /// <returns>The criteria.</returns>
    private MessageSearchCriteria EnteredCriteria()
    {
        return Filter.BuildCriteria(SearchText, SelectedNode, _timeProvider.LocalTimeZone);
    }

    /// <summary>
    /// Opens a compose window for a new message.
    /// </summary>
    /// <returns>A task that completes when the window has been opened.</returns>
    [RelayCommand]
    private Task ComposeAsync() => ComposeToAsync(string.Empty);

    /// <summary>
    /// Opens a compose window replying to the selected message.
    /// </summary>
    /// <returns>A task that completes when the window has been opened.</returns>
    [RelayCommand(CanExecute = nameof(HasSelectedMessage))]
    private async Task ReplyAsync()
    {
        await _dialogs.ShowComposeAsync(_accounts, ComposeTemplates.Reply(SelectedMessage!.Message, _localizer));
    }

    /// <summary>
    /// Opens a compose window forwarding the selected message.
    /// </summary>
    /// <returns>A task that completes when the window has been opened.</returns>
    [RelayCommand(CanExecute = nameof(HasSelectedMessage))]
    private async Task ForwardAsync()
    {
        await _dialogs.ShowComposeAsync(_accounts, ComposeTemplates.Forward(SelectedMessage!.Message, _localizer));
    }

    /// <summary>
    /// Toggles the flagged (starred) state of the selected message.
    /// </summary>
    /// <returns>A task that completes when the state has been saved.</returns>
    [RelayCommand(CanExecute = nameof(HasSelectedMessage))]
    private Task ToggleFlagAsync() => ToggleFlagOfAsync(SelectedMessage!);

    /// <summary>
    /// Toggles the flagged (starred) state of a message, which need not be the selected or even a listed one.
    /// </summary>
    /// <param name="item">The message.</param>
    /// <returns>A task that completes when the state has been saved.</returns>
    internal async Task ToggleFlagOfAsync(MessageItemViewModel item)
    {
        var flagged = !item.IsFlagged;

        // A message window can hold another object than the list does for the same message.
        List<MessageItemViewModel> shown = [item, .. Messages.Where(m => m.Id == item.Id && !ReferenceEquals(m, item))];
        shown.ForEach(m => m.IsFlagged = flagged);
        try
        {
            await _dispatcher.SendAsync(new SetMessageFlaggedCommand(item.Message.AccountId, item.Id, flagged));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Roll back the optimistic update and tell the user; a failed star must not crash the UI.
            shown.ForEach(m => m.IsFlagged = !flagged);
            StatusText = _localizer.Format("Error_Format", _localizer["Error_Flag"], ex.Message);
        }
    }

    /// <summary>
    /// Marks the read messages among the selected ones as unread. The selection is kept, so they stay unread until they
    /// are selected again.
    /// </summary>
    /// <returns>A task that completes when the states have been saved or the failure is reported.</returns>
    [RelayCommand(CanExecute = nameof(CanMarkUnread), AllowConcurrentExecutions = true)]
    private async Task MarkSelectedUnreadAsync()
    {
        var targets = ActionTargets().Where(t => t.IsRead).ToList();
        foreach (var item in targets)
        {
            item.IsRead = false;
        }

        RefreshNewMailBar();
        var saved = 0;
        await GuardedAsync("Error_MarkUnread", async () =>
        {
            foreach (var item in targets)
            {
                await _dispatcher.SendAsync(new SetMessageReadCommand(item.Message.AccountId, item.Id, false));
                saved++;
            }
        });

        // Rolls back the messages whose new state could not be saved.
        foreach (var item in targets.Skip(saved))
        {
            item.IsRead = true;
        }

        RefreshNewMailBar();
        MarkSelectedUnreadCommand.NotifyCanExecuteChanged();
        foreach (var accountId in targets.Select(t => t.Message.AccountId).Distinct())
        {
            StartUnreadRefresh(accountId);
        }
    }

    /// <summary>
    /// Deletes the selected messages, after the confirmation the settings ask for. They leave the list at once; the mail
    /// server is told in the background.
    /// </summary>
    /// <returns>A task that completes when the deletion has been queued or cancelled.</returns>
    [RelayCommand(CanExecute = nameof(CanDelete), AllowConcurrentExecutions = true)]
    private async Task DeleteSelectedAsync()
    {
        var targets = ActionTargets();
        if (targets.Count == 0 || !await ConfirmDeletionAsync(targets))
        {
            return;
        }

        var keys = targets.Select(t => new MessageKey(t.Message.AccountId, t.Id)).ToList();
        RemoveFromList(targets);
        await GuardedAsync("Error_DeleteMessage", async () =>
        {
            await _dispatcher.SendAsync(new DeleteMessagesCommand(keys));
            StatusText = _localizer.Format("Status_DeleteQueued", keys.Count);
        });
        foreach (var accountId in keys.Select(k => k.AccountId).Distinct())
        {
            StartUnreadRefresh(accountId);
        }

        // Fills the page up again, and brings the messages back if they could not be queued.
        await ReloadViewAsync();

        // The reload may have replaced the rows again, taking the focus with them.
        MessageListFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Moves the selected messages to a folder of their account. They leave the list at once; the mail server is told in the
    /// background. No confirmation is asked, because moving them back undoes it.
    /// </summary>
    /// <param name="folder">The target folder.</param>
    /// <returns>A task that completes when the move has been queued.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task MoveSelectedAsync(FolderNodeViewModel? folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var selected = ActionTargets();
        var accountId = folder.Folder.AccountId;
        if (selected.Any(t => t.Message.AccountId != accountId))
        {
            // Mail cannot be moved between accounts.
            return;
        }

        // A search can list messages of several folders, some of them already in the target.
        var targets = selected.Where(t => t.Message.FolderId != folder.Folder.Id).ToList();
        if (targets.Count == 0)
        {
            return;
        }

        await QueueMovesAsync(
            "Error_MoveMessage",
            [new MoveBatch(accountId, folder.Folder.Id, targets)],
            () => _localizer.Format("Status_MoveQueued", targets.Count, folder.Name));
    }

    /// <summary>
    /// Moves the selected messages to the archive folder of their account; a selection may span accounts. Messages that
    /// are already there, or whose account has no archive folder, stay. No confirmation is asked, as for any move.
    /// </summary>
    /// <returns>A task that completes when the moves have been queued.</returns>
    [RelayCommand(CanExecute = nameof(CanArchive), AllowConcurrentExecutions = true)]
    private async Task ArchiveSelectedAsync()
    {
        var targets = ActionTargets();
        var archives = targets
            .Select(t => t.Message.AccountId)
            .Distinct()
            .ToDictionary(id => id, ArchiveFolderOf);
        var batches = targets
            .Where(t => archives[t.Message.AccountId] is { } archive && t.Message.FolderId != archive.Id)
            .GroupBy(t => t.Message.AccountId)
            .Select(g => new MoveBatch(g.Key, archives[g.Key]!.Id, [.. g]))
            .ToList();
        if (batches.Count == 0)
        {
            return;
        }

        var count = batches.Sum(b => b.Messages.Count);
        await QueueMovesAsync("Error_ArchiveMessage", batches, () => _localizer.Format("Status_ArchiveQueued", count));
    }

    /// <summary>
    /// Takes messages out of the list and queues their moves.
    /// </summary>
    /// <param name="errorKey">The resource key describing the action if queuing fails.</param>
    /// <param name="batches">The moves, one per account.</param>
    /// <param name="queuedStatus">Creates the status text shown once everything is queued.</param>
    /// <returns>A task that completes when the moves have been queued and the view reloaded.</returns>
    private async Task QueueMovesAsync(string errorKey, IReadOnlyList<MoveBatch> batches, Func<string> queuedStatus)
    {
        // The identifiers are read before the list changes.
        var commands = batches
            .Select(b => new MoveMessagesCommand(b.AccountId, [.. b.Messages.Select(m => m.Id)], b.TargetFolderId))
            .ToList();
        RemoveFromList([.. batches.SelectMany(b => b.Messages)]);
        await GuardedAsync(errorKey, async () =>
        {
            foreach (var command in commands)
            {
                await _dispatcher.SendAsync(command);
            }

            StatusText = queuedStatus();
        });
        foreach (var command in commands)
        {
            StartUnreadRefresh(command.AccountId);
        }

        // Fills the page up again, and brings the messages back if they could not be queued.
        await ReloadViewAsync();
    }

    /// <summary>
    /// Gets the folder archived messages of a loaded account are moved to.
    /// </summary>
    /// <param name="accountId">The account identifier.</param>
    /// <returns>The folder, or <see langword="null"/> if the account is not loaded or has no archive folder.</returns>
    private MailFolder? ArchiveFolderOf(Guid accountId)
    {
        var node = Accounts.FirstOrDefault(a => a.Account.Id == accountId);
        return node is null ? null : ArchiveFolderResolver.Resolve(node.Account, node.Folders.Select(f => f.Folder));
    }

    /// <summary>
    /// Marks every downloaded message of a folder as read.
    /// </summary>
    /// <param name="node">The folder node the menu was opened on.</param>
    /// <returns>A task that completes when the messages are shown as read or the failure is reported.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task MarkFolderReadAsync(FolderNodeViewModel? node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var marked = false;
        await GuardedAsync("Error_MarkRead", async () =>
        {
            await _dispatcher.SendAsync(new MarkFolderReadCommand(node.Folder.AccountId, node.Folder.Id));
            marked = true;
        });
        if (!marked)
        {
            return;
        }

        foreach (var item in Messages.Where(m => m.Message.FolderId == node.Folder.Id))
        {
            item.IsRead = true;
        }

        StartUnreadRefresh(node.Folder.AccountId);

        // A search for unread messages must drop the rows that no longer match.
        await ReloadViewAsync();
    }

    /// <summary>
    /// Deletes every message of a folder after the user confirmed, including those that were never downloaded.
    /// </summary>
    /// <param name="node">The folder node the menu was opened on.</param>
    /// <returns>A task that completes when the deletion has been queued or cancelled.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task EmptyFolderAsync(FolderNodeViewModel? node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!node.CanEmpty)
        {
            return;
        }

        var permanent = node.Folder.Role == FolderRole.Trash || !HasTrash(node.Folder.AccountId);
        var text = permanent
            ? _localizer.Format("Confirm_EmptyFolder_Permanent", node.Name, node.Account.EmailAddress)
            : _localizer.Format("Confirm_EmptyFolder_ToTrash", node.Name, node.Account.EmailAddress);
        if (!await _dialogs.ConfirmAsync(_localizer["Confirm_EmptyFolder_Title"], text, _localizer["Toolbar_Delete"]))
        {
            return;
        }

        var queued = false;
        await GuardedAsync("Error_EmptyFolder", async () =>
        {
            queued = await _dispatcher.SendAsync(new EmptyFolderCommand(node.Folder.AccountId, node.Folder.Id));
            StatusText = queued
                ? _localizer.Format("Status_EmptyQueued", node.Name)
                : _localizer.Format("Status_NothingToDelete", node.Name);
        });
        if (queued)
        {
            StartUnreadRefresh(node.Folder.AccountId);
            RemoveFromList([.. Messages.Where(m => m.Message.FolderId == node.Folder.Id)]);
            await ReloadViewAsync();
        }
    }

    /// <summary>
    /// Removes the local copy of a folder the server no longer lists, after the user confirmed. The server is not contacted.
    /// </summary>
    /// <param name="node">The folder node the menu was opened on.</param>
    /// <returns>A task that completes when the folder is removed or the request was cancelled.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task RemoveFolderAsync(FolderNodeViewModel? node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!node.IsDeletedOnServer)
        {
            return;
        }

        var text = _localizer.Format("Confirm_RemoveFolder_Text", node.Name, node.Account.EmailAddress);
        if (!await _dialogs.ConfirmAsync(_localizer["Confirm_RemoveFolder_Title"], text, _localizer["Toolbar_Delete"]))
        {
            return;
        }

        var removed = false;
        await GuardedAsync("Error_RemoveFolder", async () =>
        {
            removed = await _dispatcher.SendAsync(new RemoveFolderCommand(node.Folder.AccountId, node.Folder.Id));
            if (removed)
            {
                StatusText = _localizer.Format("Status_FolderRemoved", node.Name);
            }
        });

        // The tree drops the node and, when it was selected, falls back to the unified inbox; the counts and the list follow.
        await GuardedAsync("Error_Refresh", ReloadAccountsAsync);
        if (removed)
        {
            StartUnreadRefresh(node.Folder.AccountId);
            await ReloadViewAsync();
        }
    }

    /// <summary>
    /// Gets the messages a delete or move applies to, in list order: the selection, or the message shown in the reading pane.
    /// </summary>
    /// <returns>The messages to act on.</returns>
    private List<MessageItemViewModel> ActionTargets()
    {
        var selected = SelectedMessages.ToHashSet();
        if (selected.Count == 0 && SelectedMessage is { } single)
        {
            selected.Add(single);
        }

        return [.. Messages.Where(selected.Contains)];
    }

    /// <summary>
    /// Brings the "mark as unread" entry of the message menu up to date; called when the menu opens, because the read
    /// state of a listed message can change without the selection changing.
    /// </summary>
    public void RefreshReadMenu()
    {
        MarkSelectedUnreadCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Brings the AI entry of the message menu up to date; called when the menu opens.
    /// </summary>
    public void RefreshAiMenu()
    {
        ClassifySelectedCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Asks for labels for the selected messages and lets the user apply them.
    /// </summary>
    /// <returns>A task that completes when the dialog has closed and the list shows the changes.</returns>
    [RelayCommand(CanExecute = nameof(CanClassify))]
    private async Task ClassifySelectedAsync()
    {
        var targets = ActionTargets();
        if (targets.Count == 0)
        {
            return;
        }

        if (await _dialogs.ShowClassifyAsync([.. targets.Select(t => t.Message)], [.. _labels]))
        {
            // The dialog may have created labels.
            await GuardedAsync("Error_SetLabel", () => ReloadLabelsAsync());

            // Existing labels may have been applied, which leaves the label tree as it is.
            StartLabelStatsRefresh();
            await ReloadViewAsync();
        }
    }

    /// <summary>
    /// Rebuilds the entries of the "move to" menu for the current selection. Called when the menu opens, and only then:
    /// entries removed while one of them is being clicked would keep the menu from closing.
    /// </summary>
    public void RefreshMoveTargets()
    {
        var targets = ActionTargets();
        IReadOnlyList<FolderNodeViewModel> folders = [];
        if (targets.Count > 0
            && targets.All(t => t.Message.AccountId == targets[0].Message.AccountId)
            && !targets.Any(IsInDeletedFolder))
        {
            // The folder holding every selected message is no target.
            var source = targets.All(t => t.Message.FolderId == targets[0].Message.FolderId) ? targets[0].Message.FolderId : (Guid?)null;
            folders = [.. Accounts
                .Where(a => a.Account.Id == targets[0].Message.AccountId)
                .SelectMany(a => a.Folders)
                .Where(f => f.Folder.Id != source && !f.IsDeletedOnServer)];
        }

        MoveTargets.Clear();
        foreach (var folder in folders)
        {
            MoveTargets.Add(new MoveTargetViewModel(folder, MoveSelectedCommand));
        }

        OnPropertyChanged(nameof(CanMove));
    }

    /// <summary>
    /// Rebuilds the entries of the "Labels" submenu for the current selection. Called when the menu opens, and only then,
    /// for the same reason as <see cref="RefreshMoveTargets"/>. A label is ticked when every selected message carries it;
    /// the menu stays open after a click, so the ticks are then kept up to date by <see cref="ApplyLabelToSelectionAsync"/>.
    /// </summary>
    public void RefreshLabelTargets()
    {
        var targets = ActionTargets();
        LabelTargets.Clear();
        if (targets.Count > 0)
        {
            foreach (var label in _labels)
            {
                var all = targets.All(t => t.Message.Labels.Any(l => l.Id == label.Id));
                LabelTargets.Add(new LabelTargetViewModel(label, all, ApplyLabelToSelectionCommand));
            }

            LabelTargets.Add(new LabelTargetViewModel(_localizer["Labels_Manage"], ManageLabelsCommand));
        }

        OnPropertyChanged(nameof(CanLabel));
    }

    /// <summary>
    /// Adds a label to every selected message, or removes it from all of them when all of them carry it right now. The
    /// menu stays open, so clicks are queued one after the other and the ticks of the entries follow the result. When
    /// there is nothing left to act on, the entries are cleared and the menu is asked to close.
    /// </summary>
    /// <param name="target">The chosen entry of the "Labels" submenu.</param>
    /// <returns>A task that completes when the messages have been updated.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ApplyLabelToSelectionAsync(LabelTargetViewModel? target)
    {
        if (target?.Label is not { } label)
        {
            return;
        }

        await _labelGate.WaitAsync();
        try
        {
            await ApplyLabelCoreAsync(label);
        }
        finally
        {
            _labelGate.Release();
        }
    }

    /// <summary>
    /// Changes one label of the current selection; see <see cref="ApplyLabelToSelectionAsync"/>. Runs under the label gate.
    /// </summary>
    /// <param name="label">The label to add or remove.</param>
    /// <returns>A task that completes when the messages have been updated.</returns>
    private async Task ApplyLabelCoreAsync(Label label)
    {
        // The direction comes from the messages as they are now, not from the state when the menu opened, because the
        // menu stays open and the same entry can be chosen again.
        var current = ActionTargets();
        if (current.Count == 0)
        {
            // A reload replaced the messages under the open menu: the entries describe nothing, so start over.
            CloseLabelMenu();
            return;
        }

        var assigned = !current.All(t => t.Message.Labels.Any(l => l.Id == label.Id));
        var failed = false;
        foreach (var item in current)
        {
            if (item.Message.Labels.Any(l => l.Id == label.Id) == assigned)
            {
                continue;
            }

            try
            {
                await _dispatcher.SendAsync(new SetMessageLabelCommand(item.Message.AccountId, item.Id, label.Id, assigned));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Keep going, so one failing message does not leave the others unlabelled; the user is told once below.
                _logger.LogWarning(ex, "Could not change a label of a message.");
                failed = true;
                continue;
            }

            if (assigned)
            {
                item.Message.AddLabel(label);
            }
            else
            {
                item.Message.RemoveLabel(label.Id);
            }

            item.RefreshLabels();
            if (!assigned && SelectedNode is LabelNodeViewModel node && node.Label.Id == label.Id)
            {
                // The label view lists messages carrying the label, so the message no longer belongs there.
                SelectedMessages.Remove(item);
                if (ReferenceEquals(SelectedMessage, item))
                {
                    SelectedMessage = null;
                }

                Messages.Remove(item);
                ShowEmptyState();
            }
        }

        // Show the real state in the entries that are still on screen (the menu is not rebuilt while it stays open).
        var remaining = ActionTargets();
        if (remaining.Count == 0)
        {
            // The last selected message left a label view: nothing is left for the entries to act on.
            CloseLabelMenu();
        }
        else
        {
            foreach (var entry in LabelTargets)
            {
                if (entry.Label is { } entryLabel)
                {
                    entry.IsAssigned = remaining.All(t => t.Message.Labels.Any(l => l.Id == entryLabel.Id));
                }
            }
        }

        RebuildLabelChoices();
        StartLabelStatsRefresh();
        if (failed)
        {
            StatusText = _localizer["Error_SetLabel"];
        }
    }

    /// <summary>
    /// Empties the "Labels" submenu and asks the view to close the message context menu, because no message is left for
    /// its entries to act on.
    /// </summary>
    private void CloseLabelMenu()
    {
        LabelTargets.Clear();
        OnPropertyChanged(nameof(CanLabel));
        MessageMenuCloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Asks the user once to confirm a deletion, saying whether the messages can still be recovered from Trash. Nothing
    /// is asked when the user switched the confirmation off and every message can be recovered.
    /// </summary>
    /// <param name="targets">The messages to delete.</param>
    /// <returns><see langword="true"/> if the deletion may go ahead.</returns>
    private async Task<bool> ConfirmDeletionAsync(List<MessageItemViewModel> targets)
    {
        var permanent = targets.Count(t => WillDeletePermanently(t.Message));
        if (permanent == 0 && _settings is { ConfirmBeforeDelete: false })
        {
            return true;
        }

        string text;
        if (targets.Count == 1)
        {
            text = permanent == 1
                ? _localizer.Format("Confirm_Delete_Permanent", targets[0].Subject)
                : _localizer.Format("Confirm_Delete_ToTrash", targets[0].Subject);
        }
        else if (permanent == 0)
        {
            text = _localizer.Format("Confirm_DeleteMany_ToTrash", targets.Count);
        }
        else if (permanent == targets.Count)
        {
            text = _localizer.Format("Confirm_DeleteMany_Permanent", targets.Count);
        }
        else
        {
            text = _localizer.Format("Confirm_DeleteMany_Mixed", targets.Count - permanent, permanent);
        }

        return await _dialogs.ConfirmAsync(_localizer["Confirm_Delete_Title"], text, _localizer["Toolbar_Delete"]);
    }

    /// <summary>
    /// Takes messages out of the list at once. If the shown message is among them, the next remaining one is selected.
    /// </summary>
    /// <param name="removed">The messages to remove.</param>
    private void RemoveFromList(List<MessageItemViewModel> removed)
    {
        if (removed.Count == 0)
        {
            return;
        }

        // A load that started before the deletion would bring the messages back, so its result is discarded.
        _loadVersion++;
        var gone = removed.ToHashSet();
        MessageItemViewModel? next = null;
        if (SelectedMessage is { } shown && gone.Contains(shown))
        {
            var index = Math.Max(0, Messages.IndexOf(shown));
            next = Messages.Skip(index).FirstOrDefault(m => !gone.Contains(m))
                ?? Messages.Take(index).LastOrDefault(m => !gone.Contains(m));
            SelectedMessage = null;
        }

        SelectedMessages.Clear();
        foreach (var item in gone)
        {
            Messages.Remove(item);
        }

        if (next is not null)
        {
            SelectedMessage = next;
        }

        MessageListFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Reloads the listed view, a search included, keeping the pages already loaded.
    /// </summary>
    /// <returns>A task that completes when the list has been replaced.</returns>
    private async Task ReloadViewAsync()
    {
        if (_shownSearch is not { } search)
        {
            _loadTask = LoadMessagesAsync(SelectedNode, keepLoaded: true);
            await _loadTask;
            return;
        }

        if (_requestedSearch is { } running && running != search)
        {
            // A newer search is still running and will show current data itself; reloading the old one would replace it.
            return;
        }

        var cancellation = ReplaceSearchCancellation();
        var version = ++_loadVersion;
        var take = Math.Max(PageSize, Messages.Count);
        await GuardedAsync("Error_Search", async () =>
        {
            IReadOnlyList<MailMessage> results;
            try
            {
                results = await FetchPageAsync(SelectedNode, search, 0, take, cancellation.Token);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                // A newer search or load replaced this reload and owns the list now.
                return;
            }

            if (version == _loadVersion)
            {
                _hasMore = results.Count >= take;
                ReplaceMessages(results);
                ShowEmptyState();
            }
        });
    }

    /// <summary>
    /// Removes an account and its local data after the user confirmed; the mailbox on the server is not touched.
    /// </summary>
    /// <param name="node">The account node the menu was opened on.</param>
    /// <returns>A task that completes when the account has been removed or the action was cancelled.</returns>
    [RelayCommand]
    private async Task DeleteAccountAsync(AccountNodeViewModel? node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var address = node.Account.EmailAddress;
        if (!await _dialogs.ConfirmAsync(
                _localizer["Confirm_DeleteAccount_Title"],
                _localizer.Format("Confirm_DeleteAccount_Text", address),
                _localizer["Menu_Account_Delete"]))
        {
            return;
        }

        var deleted = false;
        await GuardedAsync("Error_DeleteAccount", async () =>
        {
            await _dispatcher.SendAsync(new AccountCommands.DeleteAccountCommand(node.Account.Id));
            deleted = true;
        });
        var deleteError = deleted ? null : StatusText;

        // Reload even after a failure: the rows may already be gone (for example when only the secret removal failed),
        // and the tree must not keep a node for an account that no longer exists.
        await GuardedAsync("Error_LoadAccounts", ReloadAccountsAsync);
        if (deleted || !Accounts.Contains(node))
        {
            // Cross-account views (unified inbox, labels, search results) may still list the removed account's messages.
            await ReloadViewAsync();
        }

        StatusText = deleted ? _localizer.Format("Status_AccountDeleted", address) : deleteError ?? StatusText;
    }

    /// <summary>
    /// Opens the settings dialog of an account and synchronizes the account if its server or password changed.
    /// </summary>
    /// <param name="node">The account node the menu was opened on.</param>
    /// <returns>A task that completes when the dialog was closed and the follow-up sync is done.</returns>
    [RelayCommand]
    private async Task EditAccountAsync(AccountNodeViewModel? node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var id = node.Account.Id;
        var result = await _dialogs.ShowEditAccountAsync(node.Account, [.. node.Folders.Select(f => f.Folder)]);

        // Reload even after a cancel: closing the dialog can race with a save that was already being written.
        await GuardedAsync("Error_LoadAccounts", ReloadAccountsAsync);
        if (result is null || _accounts.FirstOrDefault(a => a.Id == id) is not { } account)
        {
            return;
        }

        StatusText = _localizer.Format("Status_AccountUpdated", account.EmailAddress);
        if (result.ConnectionChanged)
        {
            await SyncAccountsAsync([account]);
        }
    }

    /// <summary>
    /// Signs an OAuth account in again in the browser, then synchronizes it.
    /// </summary>
    /// <param name="node">The account node the menu was opened on.</param>
    /// <returns>A task that completes when the sign-in and the follow-up sync are done.</returns>
    [RelayCommand]
    private async Task ReauthenticateAccountAsync(AccountNodeViewModel? node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var account = node.Account;
        var signedIn = false;
        BeginBusy();
        try
        {
            StatusText = _localizer.Format("Status_Reauthenticating", account.EmailAddress);
            await GuardedAsync("Error_Reauthenticate", async () =>
            {
                await _dispatcher.SendAsync(new AccountCommands.ReauthenticateOAuthAccountCommand(account.Id));
                signedIn = true;
            });
        }
        finally
        {
            EndBusy();
        }

        if (signedIn)
        {
            await SyncAccountsAsync([account]);
        }
    }

    /// <summary>
    /// Determines whether deleting a message removes it for good: it already sits in a Trash folder, or its account has none.
    /// </summary>
    /// <param name="message">The message to delete.</param>
    /// <returns><see langword="true"/> if the deletion cannot be undone on the server.</returns>
    private bool WillDeletePermanently(MailMessage message)
    {
        var folders = Accounts.FirstOrDefault(a => a.Account.Id == message.AccountId)?.Folders;
        if (folders is null)
        {
            // The account is not loaded, so the Trash folder cannot be ruled out; the stronger wording is the safe one.
            return true;
        }

        var inTrash = folders.Any(f => f.Folder.Id == message.FolderId && f.Folder.Role == FolderRole.Trash);
        return inTrash || !HasTrash(message.AccountId);
    }

    /// <summary>
    /// Determines whether a loaded account has a Trash folder.
    /// </summary>
    /// <param name="accountId">The account identifier.</param>
    /// <returns><see langword="true"/> if deleted messages of the account can be moved to Trash.</returns>
    private bool HasTrash(Guid accountId)
    {
        return Accounts.Any(a => a.Account.Id == accountId && a.Folders.Any(f => f.Folder.Role == FolderRole.Trash));
    }

    /// <summary>
    /// Opens the settings window, or brings the open one to the front.
    /// </summary>
    /// <returns>A task that completes when the dialog service is done with the request.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task OpenSettingsAsync()
    {
        await _dialogs.ShowSettingsAsync();
    }

    /// <summary>
    /// Opens the label manager and reloads the labels, and the list they decorate, afterwards.
    /// </summary>
    /// <returns>A task that completes when the manager has been closed and the view is up to date.</returns>
    [RelayCommand]
    private async Task ManageLabelsAsync()
    {
        await _dialogs.ShowLabelManagerAsync();
        await RefreshAsync();
    }

    /// <summary>
    /// Edits the name and color of a label chosen in the tree.
    /// </summary>
    /// <param name="node">The label node.</param>
    /// <returns>A task that completes when the label has been saved or the dialog was cancelled.</returns>
    [RelayCommand]
    private async Task EditLabelNodeAsync(LabelNodeViewModel? node)
    {
        ArgumentNullException.ThrowIfNull(node);
        await ApplyLabelChangeAsync(await _labelEditor.EditAsync(node));
    }

    /// <summary>
    /// Deletes a label chosen in the tree after a confirmation; the messages that carried it are kept.
    /// </summary>
    /// <param name="node">The label node.</param>
    /// <returns>A task that completes when the label has been deleted or the action was cancelled.</returns>
    [RelayCommand]
    private async Task DeleteLabelNodeAsync(LabelNodeViewModel? node)
    {
        ArgumentNullException.ThrowIfNull(node);
        await ApplyLabelChangeAsync(await _labelEditor.DeleteAsync(node));
    }

    /// <summary>
    /// Renames a group of the label tree, which gives every label below it the new prefix.
    /// </summary>
    /// <param name="node">The group node.</param>
    /// <returns>A task that completes when the group has been renamed or the dialog was cancelled.</returns>
    [RelayCommand]
    private async Task RenameLabelGroupAsync(LabelGroupNodeViewModel? node)
    {
        ArgumentNullException.ThrowIfNull(node);
        await ApplyLabelChangeAsync(await _labelEditor.RenameGroupAsync(node));
    }

    /// <summary>
    /// Deletes a group of the label tree with every label below it, after a confirmation; the messages are kept.
    /// </summary>
    /// <param name="node">The group node.</param>
    /// <returns>A task that completes when the labels have been deleted or the action was cancelled.</returns>
    [RelayCommand]
    private async Task DeleteLabelGroupAsync(LabelGroupNodeViewModel? node)
    {
        ArgumentNullException.ThrowIfNull(node);
        await ApplyLabelChangeAsync(await _labelEditor.DeleteGroupAsync(node));
    }

    /// <summary>
    /// Shows the error of a label change in the status line and reloads the labels, unless nothing was sent.
    /// </summary>
    /// <param name="change">What the label operation did.</param>
    /// <returns>A task that completes when the labels have been reloaded.</returns>
    private async Task ApplyLabelChangeAsync(LabelChange change)
    {
        if (!change.Attempted)
        {
            return;
        }

        if (change.Error is not null)
        {
            StatusText = change.Error;
        }

        await RefreshAsync();
    }

    /// <summary>
    /// Opens the contacts window, and a compose window afterwards when the user chose someone to write to.
    /// </summary>
    /// <returns>A task that completes when the windows have been handled.</returns>
    [RelayCommand]
    private Task OpenContactsAsync() => ShowContactsAsync(null);

    /// <summary>
    /// Shows the contacts window and writes to the recipient it returns.
    /// </summary>
    /// <param name="request">An address to show or add, or <see langword="null"/>.</param>
    /// <returns>A task that completes when the windows have been handled.</returns>
    private async Task ShowContactsAsync(ContactsRequest? request)
    {
        var result = await _dialogs.ShowContactsAsync(request);

        // Contacts change only in that window.
        await ReloadContactNamesAsync();
        if (result?.WriteTo is { } recipient)
        {
            await ComposeToAsync(recipient);
        }
        else if (result?.Correspondents is { } addresses)
        {
            await ShowCorrespondenceAsync(addresses);
        }
    }

    /// <summary>
    /// Reads the address book again and shows its names on the listed messages.
    /// </summary>
    /// <returns>A task that completes when the names are shown.</returns>
    private async Task ReloadContactNamesAsync()
    {
        await _contacts.ReloadAsync();
        RefreshContactNames();
    }

    /// <summary>
    /// Shows the names again when the directory formats them differently. The settings window raises this on the UI
    /// thread.
    /// </summary>
    /// <param name="sender">The directory.</param>
    /// <param name="e">The event arguments.</param>
    private void OnContactNamesChanged(object? sender, EventArgs e) => RefreshContactNames();

    /// <summary>
    /// Shows the listed messages and those in windows of their own in the new theme. Raised on the UI thread.
    /// </summary>
    /// <param name="sender">The theme source.</param>
    /// <param name="e">The event arguments.</param>
    private void OnColorModeChanged(object? sender, EventArgs e)
    {
        foreach (var message in ShownMessages())
        {
            message.IsDarkTheme = _colorMode?.IsHtmlMailDark ?? false;
        }
    }

    /// <summary>
    /// Re-reads the address book names of the listed messages.
    /// </summary>
    private void RefreshContactNames()
    {
        foreach (var message in ShownMessages())
        {
            message.RefreshContacts();
        }
    }

    /// <summary>
    /// Rebuilds the entries of the "add to contacts" and correspondence menus: the sender and the recipients of the selected message, without
    /// the own accounts. Called when the menu opens, like <see cref="RefreshMoveTargets"/>.
    /// </summary>
    public void RefreshContactTargets()
    {
        ContactTargets.Clear();
        CorrespondenceTargets.Clear();
        if (SelectedMessages.Count <= 1 && SelectedMessage is { } item)
        {
            var seen = new HashSet<string>(_accounts.Select(a => a.EmailAddress), StringComparer.OrdinalIgnoreCase);
            AddContactTarget(
                who => _localizer.Format("Menu_Message_ContactFrom", who),
                item.Message.FromName,
                item.Message.FromAddress,
                seen);
            foreach (var recipient in RecipientList.Split(item.Message.Recipients).Select(RecipientList.Parse))
            {
                AddContactTarget(
                    who => _localizer.Format("Menu_Message_ContactTo", who),
                    recipient.Name,
                    recipient.Address,
                    seen);
            }
        }

        OnPropertyChanged(nameof(CanAddContact));
        OnPropertyChanged(nameof(CanShowCorrespondence));
    }

    /// <summary>
    /// Adds one entry to the "add to contacts" and correspondence menus unless the address cannot be a contact or is listed already.
    /// </summary>
    /// <param name="describe">Writes the menu text, which says whether it is the sender or a recipient.</param>
    /// <param name="name">The name that came with the mail.</param>
    /// <param name="address">The address.</param>
    /// <param name="seen">The addresses to leave out; the added one joins them.</param>
    private void AddContactTarget(Func<string, string> describe, string name, string address, HashSet<string> seen)
    {
        if (!AddressText.CanBeContact(address) || !seen.Add(address))
        {
            return;
        }

        var header = describe(AddressText.Full(_contacts, name, address));
        CorrespondenceTargets.Add(new ContactTargetViewModel(header, new AsyncRelayCommand(() => ShowCorrespondenceOfAsync(address))));
        if (_contacts.Contains(address))
        {
            header = _localizer.Format("Menu_Message_ContactSaved", header);
        }

        var request = new ContactsRequest(name, address);
        ContactTargets.Add(new ContactTargetViewModel(header, new AsyncRelayCommand(() => ShowContactsAsync(request))));
    }

    /// <summary>
    /// Opens a compose window for a new message from the account of the current view.
    /// </summary>
    /// <param name="to">The initial recipient list.</param>
    /// <returns>A task that completes when the window has been opened.</returns>
    private Task ComposeToAsync(string to)
    {
        var accountId = ScopeAccountId(SelectedNode) ?? (_accounts.Count > 0 ? _accounts[0].Id : null);
        return ComposeToAsync(accountId, to);
    }

    /// <summary>
    /// Opens a compose window for a new message.
    /// </summary>
    /// <param name="accountId">The account to send from by default, if known.</param>
    /// <param name="to">The initial recipient list.</param>
    /// <returns>A task that completes when the window has been opened.</returns>
    private async Task ComposeToAsync(Guid? accountId, string to)
    {
        await _dialogs.ShowComposeAsync(_accounts, new ComposeRequest(ComposeMode.New, accountId, to, string.Empty, string.Empty, null));
    }

    /// <summary>
    /// Attaches a label to the selected message or removes it, following the state of the choice.
    /// </summary>
    /// <param name="choice">The ticked or unticked label entry; its <see cref="MessageLabelChoiceViewModel.IsAssigned"/> holds the desired state.</param>
    /// <returns>A task that completes when the state has been saved.</returns>
    [RelayCommand]
    private async Task ToggleMessageLabelAsync(MessageLabelChoiceViewModel? choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        if (SelectedMessage is not { } item)
        {
            return;
        }

        var assigned = choice.IsAssigned;
        try
        {
            await _dispatcher.SendAsync(new SetMessageLabelCommand(item.Message.AccountId, item.Id, choice.Label.Id, assigned));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Roll back the optimistic tick and tell the user; a failed label must not crash the UI.
            choice.IsAssigned = !assigned;
            StatusText = _localizer.Format("Error_Format", _localizer["Error_SetLabel"], ex.Message);
            return;
        }

        if (assigned)
        {
            item.Message.AddLabel(choice.Label);
        }
        else
        {
            item.Message.RemoveLabel(choice.Label.Id);
        }

        item.RefreshLabels();
        StartLabelStatsRefresh();
        if (!assigned && SelectedNode is LabelNodeViewModel node && node.Label.Id == choice.Label.Id)
        {
            // The label view lists messages carrying the label, so the message no longer belongs there.
            SelectedMessage = null;
            Messages.Remove(item);
            ShowEmptyState();
        }
    }

    /// <summary>
    /// Opens the HTML body of the selected message in the system browser.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanOpenHtml))]
    private void OpenHtml()
    {
        using (BeginMessageScope(SelectedMessage!))
        {
            _logger.LogInformation("Opening message {MessageId} in the browser", SelectedMessage!.Id);
        }

        _dialogs.ShowHtmlInBrowser(SelectedMessage!.Message.BodyHtml!);
    }

    /// <summary>
    /// Gets a value indicating whether a message is selected.
    /// </summary>
    private bool HasSelectedMessage => SelectedMessage is not null;

    /// <summary>
    /// Gets a value indicating whether there is at least one message to delete.
    /// </summary>
    private bool HasSelection => SelectedMessage is not null || SelectedMessages.Count > 0;

    /// <summary>
    /// Gets a value indicating whether the selected messages can be deleted: there are some, and none sits in a folder the
    /// server no longer lists, where the delete could not be carried out.
    /// </summary>
    private bool CanDelete => HasSelection && ActionTargets().All(CanDeleteMessage);

    /// <summary>
    /// Determines whether a message can be deleted: its folder is still listed by the server, and so is the account's Trash
    /// (a delete moves the message there, and the background delete refuses to use a Trash the server no longer lists).
    /// </summary>
    /// <param name="item">The message.</param>
    /// <returns><see langword="true"/> if the delete can be carried out.</returns>
    internal bool CanDeleteMessage(MessageItemViewModel item)
    {
        return !IsInDeletedFolder(item)
            && !Accounts
                .Where(a => a.Account.Id == item.Message.AccountId)
                .SelectMany(a => a.Folders)
                .Any(f => f.Folder.Role == FolderRole.Trash && f.IsDeletedOnServer);
    }

    /// <summary>
    /// Determines whether a message sits in a folder the server no longer lists.
    /// </summary>
    /// <param name="item">The message.</param>
    /// <returns><see langword="true"/> if the message is read-only because its folder is gone from the server.</returns>
    internal bool IsInDeletedFolder(MessageItemViewModel item)
    {
        return Accounts
            .Where(a => a.Account.Id == item.Message.AccountId)
            .SelectMany(a => a.Folders)
            .Any(f => f.Folder.Id == item.Message.FolderId && f.IsDeletedOnServer);
    }

    /// <summary>
    /// Gets a value indicating whether at least one of the selected messages is read.
    /// </summary>
    private bool CanMarkUnread => SelectedMessages.Count > 0
        ? SelectedMessages.Any(m => m.IsRead)
        : SelectedMessage is { IsRead: true };

    /// <summary>
    /// Gets a value indicating whether messages are selected and classification has an AI service.
    /// </summary>
    private bool CanClassify => AiAssist?.CanClassify == true && HasSelection;

    /// <summary>
    /// Gets a value indicating whether at least one of the selected messages can be moved to an archive folder.
    /// </summary>
    private bool CanArchive
    {
        get
        {
            IEnumerable<MessageItemViewModel> selected = SelectedMessages.Count > 0
                ? SelectedMessages
                : SelectedMessage is { } single ? [single] : [];

            // Looked up once per account, because this runs for every change of a large selection.
            var archives = new Dictionary<Guid, MailFolder?>();
            return selected.Any(item =>
            {
                var accountId = item.Message.AccountId;
                if (!archives.TryGetValue(accountId, out var archive))
                {
                    archives[accountId] = archive = ArchiveFolderOf(accountId);
                }

                return archive is not null && item.Message.FolderId != archive.Id && !IsInDeletedFolder(item);
            });
        }
    }

    /// <summary>
    /// Gets a value indicating whether the selected message has an HTML body.
    /// </summary>
    private bool CanOpenHtml => SelectedMessage is { HasHtml: true, Message.IsBodyHtmlLoaded: true };

    /// <summary>
    /// Loads the messages of a newly selected folder.
    /// </summary>
    /// <param name="value">The new selection.</param>
    partial void OnSelectedNodeChanged(object? value)
    {
        LogSelectedNode(value);
        NewMail = null;
        SearchText = string.Empty;
        Filter.Reset(value);
        _loadTask = LoadMessagesAsync(value);
        if (value is FolderNodeViewModel folder)
        {
            CheckFolderIfDue(folder.Folder);
        }
        else if (value is UnifiedInboxAccountNodeViewModel { InboxFolder: { } inbox })
        {
            CheckFolderIfDue(inbox.Folder);
        }
    }

    /// <summary>
    /// Starts a server check of an opened folder, so mail deleted or changed elsewhere shows without waiting for the next account sync.
    /// Skipped when the folder was checked a moment ago, which also covers the tree being rebuilt around the same selection.
    /// </summary>
    /// <param name="folder">The opened folder.</param>
    private void CheckFolderIfDue(MailFolder folder)
    {
        if (_folderChecks.TryGetValue(folder.Id, out var last) && _timeProvider.GetUtcNow() - last < FolderCheckInterval)
        {
            return;
        }

        StartFolderCheck(folder);
    }

    /// <summary>
    /// Starts a server check of a folder now and remembers when it was started.
    /// </summary>
    /// <param name="folder">The folder to check.</param>
    private void StartFolderCheck(MailFolder folder)
    {
        _folderChecks[folder.Id] = _timeProvider.GetUtcNow();
        _foldersBeingChecked.Add(folder.Id);
        _folderCheckTask = Task.WhenAll(_folderCheckTask, CheckFolderAsync(folder.AccountId, folder.Id));
    }

    /// <summary>
    /// Synchronizes one folder off the UI thread; a change is shown through the sync notification.
    /// </summary>
    /// <param name="accountId">The owning account.</param>
    /// <param name="folderId">The folder.</param>
    /// <returns>A task that completes when the check has ended.</returns>
    private async Task CheckFolderAsync(Guid accountId, Guid folderId)
    {
        try
        {
            await Task.Run(() => _dispatcher.SendAsync(new SyncFolderCommand(accountId, folderId)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The cached messages stay listed, and the regular sync retries and reports a lasting problem.
            using var logScope = _logger.BeginMailScope(AccountName(accountId), FolderName(folderId));
            _logger.LogWarning(ex, "Checking folder {FolderId} of account {AccountId} failed", folderId, accountId);
        }
        finally
        {
            // Resumes on the UI thread, where the set is used.
            _foldersBeingChecked.Remove(folderId);
        }
    }

    /// <summary>
    /// Refreshes folder names and placeholder subjects after the UI language changed.
    /// </summary>
    private void RefreshLanguage()
    {
        UnifiedInbox.RefreshLanguage();
        LocalDraftsNode.RefreshLanguage();
        _labelSection?.SetTitle(_localizer["Labels_TreeHeader"]);
        foreach (var folder in Accounts.SelectMany(a => a.Folders))
        {
            folder.RefreshLanguage();
        }

        foreach (var message in ShownMessages())
        {
            message.RefreshLanguage();
        }

        AccountPage?.Refresh();
        LabelsPage?.Refresh();
        NewMail?.Refresh();
        AiAssist?.RefreshLanguage();
        _aiActivity?.Refresh();
        foreach (var window in _messageWindows.Values)
        {
            window.AiAssist?.RefreshLanguage();
        }
    }

    /// <summary>
    /// Announces that a right-click is about to select a message, which must not mark it read: the user may only want
    /// the context menu. A message that is already selected is not affected.
    /// </summary>
    /// <param name="item">The message under the pointer.</param>
    public void BeginContextSelection(MessageItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _contextSelection = item == SelectedMessage || SelectedMessages.Contains(item) ? null : item;
    }

    /// <summary>
    /// Marks a message read when it is clicked after a right-click selected it, because that click changes no selection.
    /// </summary>
    /// <param name="item">The clicked message.</param>
    public void OpenClickedMessage(MessageItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _contextSelection = null;
        if (item != _unopenedMessage || item != SelectedMessage)
        {
            return;
        }

        _unopenedMessage = null;
        if (!item.IsRead)
        {
            _selectionTask = Task.WhenAll(_selectionTask, MarkReadAsync(item));
        }
    }

    /// <summary>
    /// Marks a newly selected unread message as read, unless a right-click selected it.
    /// </summary>
    /// <param name="value">The new selection.</param>
    partial void OnSelectedMessageChanged(MessageItemViewModel? value)
    {
        // A cleared selection says nothing yet about the right-click: replacing a selection may pass through it.
        var byContextMenu = value is not null && value == _contextSelection;
        if (value is not null)
        {
            _contextSelection = null;
            _unopenedMessage = byContextMenu ? value : null;
        }

        using (value is null ? null : BeginMessageScope(value))
        {
            _logger.LogDebug("Selected message {MessageId}", value?.Id);
        }

        RebuildLabelChoices();
        FollowNewMail(value);
        AiAssist?.Show(value?.Message);
        var sideEffects = new List<Task>();
        if (value is { IsRead: false } && !byContextMenu)
        {
            sideEffects.Add(MarkReadAsync(value));
        }

        if (value is { Message.IsBodyHtmlLoaded: false, BodyHtmlRequested: false })
        {
            // The list left the HTML out; what depends on it follows once it was read.
            value.BodyHtmlRequested = true;
            sideEffects.Add(LoadBodyHtmlAsync(value));
        }
        else if (value is not null)
        {
            ApplyHtmlRules(value, sideEffects);
        }

        if (sideEffects.Count > 0)
        {
            _selectionTask = Task.WhenAll(sideEffects);
        }

        // The message just shown was marked read above, so the one shown before it no longer counts as new.
        RefreshNewMailBar();
    }

    /// <summary>
    /// Keeps the new mail stepper in line with the selection: a message of its set moves the position, anything else ends it.
    /// </summary>
    /// <param name="selected">The newly selected message, if any.</param>
    private void FollowNewMail(MessageItemViewModel? selected)
    {
        if (NewMail is not { } navigator || selected is null)
        {
            // Clearing the selection (a refresh dropped the message) leaves the set alone.
            return;
        }

        if (navigator.Contains(selected.Id))
        {
            navigator.Follow(selected.Id);
        }
        else
        {
            NewMail = null;
        }
    }

    /// <summary>
    /// Saves a rule that always allows remote images and reports a failure; the message that asked is already allowed.
    /// </summary>
    /// <param name="item">The message the user chose the rule for.</param>
    /// <param name="rule">The sender address or domain.</param>
    /// <returns>A task that completes when the rule is saved or the failure is reported.</returns>
    private async Task RememberRemoteImagesAsync(MessageItemViewModel item, string rule)
    {
        try
        {
            await _remoteImageRules.AddAsync(rule);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The images are already shown for this message; only the saved rule is missing, so this is just reported.
            StatusText = _localizer.Format("Error_Format", _localizer["Error_SaveImageRule"], ex.Message);
        }
    }

    /// <summary>
    /// Applies what depends on the HTML body of a selected message: the saved remote image rules and the embedded images.
    /// </summary>
    /// <param name="item">The selected message, whose HTML body was read.</param>
    /// <param name="sideEffects">Collects the work that continues in the background.</param>
    private void ApplyHtmlRules(MessageItemViewModel item, List<Task> sideEffects)
    {
        if (item is { AllowRemoteImages: false } && item.HasBlockedRemoteImages && _remoteImageRules.IsAllowed(item.Message.FromAddress))
        {
            item.AllowRemoteImages = true;
        }

        if (item is { HasHtml: true, InlineImagesRequested: false } && item.HasInlineImageReferences)
        {
            item.InlineImagesRequested = true;
            sideEffects.Add(LoadInlineImagesAsync(item));
        }
    }

    /// <summary>
    /// Reads the HTML body of a message that came from a list, shows it, and then applies what depends on it.
    /// </summary>
    /// <param name="item">The selected message.</param>
    /// <returns>A task that completes when the body is shown or the failure is reported.</returns>
    private async Task LoadBodyHtmlAsync(MessageItemViewModel item)
    {
        try
        {
            var html = await _dispatcher.SendAsync(new GetMessageHtmlQuery(item.Message.AccountId, item.Id));
            item.ApplyBodyHtml(html);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Selecting the message again retries.
            item.BodyHtmlRequested = false;
            StatusText = _localizer.Format("Error_Format", _localizer["Error_LoadMessages"], ex.Message);
            return;
        }

        OpenHtmlCommand.NotifyCanExecuteChanged();
        var followUp = new List<Task>();
        ApplyHtmlRules(item, followUp);
        await Task.WhenAll(followUp);
    }

    /// <summary>
    /// Downloads the images embedded in a message from the server and shows them in the reading pane.
    /// </summary>
    /// <param name="item">The message.</param>
    /// <returns>A task that completes when the images are shown or the failure is reported.</returns>
    private async Task LoadInlineImagesAsync(MessageItemViewModel item)
    {
        try
        {
            var images = await _dispatcher.SendAsync(new GetInlineImagesQuery(item.Message.AccountId, item.Id));
            item.SetInlineImages(images);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The text of the message is readable without the pictures, so this is only reported; selecting the message again retries.
            item.InlineImagesRequested = false;
            StatusText = _localizer.Format("Error_Format", _localizer["Error_InlineImages"], ex.Message);
        }
    }

    /// <summary>
    /// Rebuilds the per-message label menu for the selected message.
    /// </summary>
    private void RebuildLabelChoices()
    {
        MessageLabelChoices.Clear();
        if (SelectedMessage is not { } item)
        {
            return;
        }

        foreach (var label in _labels)
        {
            MessageLabelChoices.Add(new MessageLabelChoiceViewModel(label, item.Message.Labels.Any(l => l.Id == label.Id), ToggleMessageLabelCommand));
        }
    }

    /// <summary>
    /// Marks a message read locally and persists the state.
    /// </summary>
    /// <param name="item">The message.</param>
    /// <returns>A task that completes when the state has been saved.</returns>
    private async Task MarkReadAsync(MessageItemViewModel item)
    {
        item.IsRead = true;
        try
        {
            await _dispatcher.SendAsync(new SetMessageReadCommand(item.Message.AccountId, item.Id, true));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Roll back the optimistic update; the message simply stays unread.
            item.IsRead = false;
            RefreshNewMailBar();
            StatusText = _localizer.Format("Error_Format", _localizer["Error_MarkRead"], ex.Message);
            return;
        }

        StartUnreadRefresh(item.Message.AccountId);
    }

    /// <summary>
    /// Saves an attachment of the selected message to a user-chosen path.
    /// </summary>
    /// <param name="attachment">The attachment.</param>
    /// <returns>A task that completes when the file has been written.</returns>
    private async Task SaveAttachmentAsync(AttachmentItemViewModel attachment)
    {
        var path = await _dialogs.PickSavePathAsync(attachment.Attachment.FileName);
        if (path is null)
        {
            return;
        }

        using (_logger.BeginMailScope(AccountName(attachment.AccountId)))
        {
            _logger.LogInformation("Saving attachment {Ordinal} of message {MessageId}", attachment.Attachment.Ordinal, attachment.Attachment.MessageId);
        }

        await GuardedAsync("Error_SaveAttachment", async () =>
        {
            StatusText = _localizer.Format("Status_Downloading", attachment.Attachment.FileName);
            var downloaded = await _dispatcher.SendAsync(
                new DownloadAttachmentQuery(attachment.AccountId, attachment.Attachment.MessageId, attachment.Attachment.Id));
            await File.WriteAllBytesAsync(path, downloaded.Content);
            AttachmentFiles.MarkFromInternet(path, _logger);
            StatusText = _localizer.Format("Status_Saved", path);
        });
    }

    /// <summary>
    /// Downloads an attachment of the selected message and opens it. Programs, scripts and the like are only offered for
    /// saving, so nothing a sender attached runs with one click.
    /// </summary>
    /// <param name="attachment">The attachment.</param>
    /// <returns>A task that completes when the system has been asked to open the file.</returns>
    private async Task OpenAttachmentAsync(AttachmentItemViewModel attachment)
    {
        var fileName = attachment.Attachment.FileName;
        if (!AttachmentFiles.CanOpen(fileName))
        {
            StatusText = _localizer.Format("Status_AttachmentOpenBlocked", fileName);
            return;
        }

        using (_logger.BeginMailScope(AccountName(attachment.AccountId)))
        {
            _logger.LogInformation("Opening attachment {Ordinal} of message {MessageId}", attachment.Attachment.Ordinal, attachment.Attachment.MessageId);
        }

        await GuardedAsync("Error_OpenAttachment", async () =>
        {
            StatusText = _localizer.Format("Status_Downloading", fileName);
            var downloaded = await _dispatcher.SendAsync(
                new DownloadAttachmentQuery(attachment.AccountId, attachment.Attachment.MessageId, attachment.Attachment.Id));
            var opened = await _dialogs.OpenAttachmentAsync(fileName, downloaded.Content);
            StatusText = opened
                ? _localizer.Format("Status_AttachmentOpened", fileName)
                : _localizer.Format("Status_AttachmentNotOpened", fileName);
        });
    }

    /// <summary>
    /// Creates what the preview window shows for an attachment, starting with the loading message.
    /// </summary>
    /// <param name="attachment">The attachment.</param>
    /// <returns>The view model of the preview.</returns>
    public AttachmentPreviewViewModel CreateAttachmentPreview(AttachmentItemViewModel attachment)
    {
        return new AttachmentPreviewViewModel(attachment, _localizer);
    }

    /// <summary>
    /// Loads the quick preview of an attachment; a failure is only logged, because the preview is optional.
    /// </summary>
    /// <param name="attachment">The attachment.</param>
    /// <param name="cancellationToken">Cancelled when the pointer leaves the attachment.</param>
    /// <returns>The preview, or <see langword="null"/> when it could not be loaded.</returns>
    public async Task<AttachmentPreview?> LoadAttachmentPreviewAsync(
        AttachmentItemViewModel attachment,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        try
        {
            return await _dispatcher.SendAsync(
                new GetAttachmentPreviewQuery(attachment.AccountId, attachment.Attachment.MessageId, attachment.Attachment.Id),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Offline, a refused sign-in or a message gone from the server all just mean "no preview"; none of them
            // deserves an error in the status line for something the user did not ask for.
            using (_logger.BeginMailScope(AccountName(attachment.AccountId)))
            {
                _logger.LogInformation(ex, "Attachment preview of message {MessageId} failed", attachment.Attachment.MessageId);
            }

            return null;
        }
    }

    /// <summary>
    /// Synchronizes the given accounts side by side and reloads the view.
    /// </summary>
    /// <param name="targets">The accounts to synchronize.</param>
    /// <returns>A task that completes when all accounts have been attempted.</returns>
    private async Task SyncAccountsAsync(List<MailAccount> targets)
    {
        if (targets.Count == 0)
        {
            return;
        }

        BeginBusy();
        try
        {
            var running = targets.ToList();
            ShowRunningSyncs(running);

            // WhenAll keeps the order of the accounts, so the problems are listed in a stable order.
            var outcomes = await Task.WhenAll(targets.Select(account => SyncOneAccountAsync(account, running)));
            var newMessages = outcomes.Sum(o => o.NewMessages);
            var problems = outcomes.Select(o => o.Problem).OfType<string>().ToList();

            await GuardedAsync("Error_Refresh", ReloadAccountsAsync);
            await ReloadViewAsync();
            StatusText = problems.Count == 0
                ? _localizer.Format("Status_SyncDone", newMessages)
                : _localizer.Format("Status_SyncDoneWithProblems", newMessages, string.Join(_localizer["Status_ProblemSeparator"], problems));
        }
        finally
        {
            EndBusy();
        }
    }

    /// <summary>
    /// Counts a long-running operation as started.
    /// </summary>
    private void BeginBusy()
    {
        _busyCount++;
        IsBusy = true;
    }

    /// <summary>
    /// Counts a long-running operation as finished; the view stays busy while others still run.
    /// </summary>
    private void EndBusy()
    {
        _busyCount--;
        IsBusy = _busyCount > 0;
    }

    /// <summary>
    /// Synchronizes one account of a manual sync and updates the status line when it is done.
    /// </summary>
    /// <param name="account">The account.</param>
    /// <param name="running">The accounts still being synchronized; the finished account is removed.</param>
    /// <returns>The number of new messages and the problem to report, if any.</returns>
    private async Task<(int NewMessages, string? Problem)> SyncOneAccountAsync(MailAccount account, List<MailAccount> running)
    {
        try
        {
            var result = await _dispatcher.SendAsync(new SyncAccountCommand(account.Id));
            var problem = result.FailedFolders.Count > 0
                ? _localizer.Format("Status_AccountFoldersFailed", account.EmailAddress, result.FailedFolders.Count)
                : null;
            return (result.NewMessages, problem);
        }
        catch (OAuthReauthenticationRequiredException)
        {
            // Not a transient failure: the stored sign-in is gone or revoked, so point the user at the fix.
            return (0, _localizer.Format("Status_ReauthenticationRequired", account.EmailAddress));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // One unreachable account must not prevent the others from synchronizing.
            return (0, $"{account.EmailAddress}: {ex.Message}");
        }
        finally
        {
            // Without a UI thread (tests) two accounts may finish at the same moment.
            lock (running)
            {
                running.Remove(account);
                ShowRunningSyncs(running);
            }
        }
    }

    /// <summary>
    /// Names the accounts still being synchronized in the status line.
    /// </summary>
    /// <param name="running">The accounts.</param>
    private void ShowRunningSyncs(List<MailAccount> running)
    {
        if (running.Count > 0)
        {
            StatusText = _localizer.Format("Status_Syncing", string.Join(", ", running.Select(a => a.EmailAddress)));
        }
    }

    /// <summary>
    /// Merges the accounts and folders from the database into the tree without disturbing unchanged nodes.
    /// </summary>
    /// <returns>A task that completes when the tree is up to date.</returns>
    private async Task ReloadAccountsAsync()
    {
        _accounts = await _dispatcher.SendAsync(new GetAccountsQuery());

        var present = _accounts.Select(a => a.Id).ToHashSet();
        foreach (var gone in Accounts.Where(n => !present.Contains(n.Account.Id)).ToList())
        {
            // Drop the node first so a selection inside it can be repaired below.
            Accounts.Remove(gone);
            TreeRoots.Remove(gone);
            if (UnifiedInbox.Children.FirstOrDefault(c => c.AccountNode == gone) is { } goneChild)
            {
                UnifiedInbox.Children.Remove(goneChild);
            }

            if (ScopeAccountId(SelectedNode) == gone.Account.Id)
            {
                SelectedNode = null;
            }
        }

        foreach (var account in _accounts)
        {
            var node = Accounts.FirstOrDefault(n => n.Account.Id == account.Id);
            if (node is null)
            {
                if (_accounts.All(a => a.Id != account.Id))
                {
                    // A newer reload removed this account while this one was awaiting folders; do not bring its node back.
                    continue;
                }

                node = new AccountNodeViewModel(account);
                node.SetExpandedSilently(account.IsExpanded);
                node.ExpandedChanged += OnAccountExpandedChangedAsync;
                TreeRoots.Insert(1 + Accounts.Count, node);
                Accounts.Add(node);
                UnifiedInbox.Children.Add(new UnifiedInboxAccountNodeViewModel(node));
            }
            else
            {
                // The newest read wins, also when this reload started before a newer one.
                node.Update(_accounts.FirstOrDefault(a => a.Id == account.Id) ?? account);
            }

            var folders = await _dispatcher.SendAsync(new GetFoldersQuery(account.Id));
            var current = node.Folders.Select(f => f.Folder.Id).ToHashSet();
            if (current.SetEquals(folders.Select(f => f.Id)))
            {
                // The same folders, but a sync may have marked one as deleted on the server or unmarked it.
                foreach (var folderNode in node.Folders)
                {
                    if (folders.FirstOrDefault(f => f.Id == folderNode.Folder.Id) is { } fresh
                        && fresh.IsDeletedOnServer != folderNode.IsDeletedOnServer)
                    {
                        folderNode.Refresh(fresh);
                    }
                }

                continue;
            }

            var selectedFolderId = (SelectedNode as FolderNodeViewModel)?.Folder.Id;
            var nodes = folders
                .Select(f => new FolderNodeViewModel(f, account, _localizer))
                .OrderBy(f => f.SortRank)
                .ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            node.Folders.Clear();
            foreach (var folderNode in nodes)
            {
                node.Folders.Add(folderNode);
            }

            if (selectedFolderId is { } id)
            {
                SelectedNode = nodes.FirstOrDefault(f => f.Folder.Id == id);
            }
            else if (SelectedNode is UnifiedInboxAccountNodeViewModel { } selectedChild && selectedChild.AccountNode == node)
            {
                // The child lists the inbox it finds in the folders, which were just replaced. A shown search is
                // reloaded as a search and the loaded pages are kept, so the search box and the list stay in step.
                await ReloadViewAsync();
            }
        }

        ApplyStoredAccountOrder();
        await RefreshLocalDraftsQuietlyAsync();
        await ReloadLabelsAsync();

        // An account may have been renamed, added or removed.
        foreach (var item in Messages)
        {
            ApplyAccountTag(item);
        }

        // The unified inbox is the view at startup and whenever the selected node disappears.
        if (SelectedNode is null && Accounts.Count > 0)
        {
            SelectedNode = UnifiedInbox;
        }

        if (Accounts.Count == 0)
        {
            ListEmptyState = EmptyState.NoAccounts;
        }
        else if (ListEmptyState == EmptyState.NoAccounts)
        {
            ListEmptyState = EmptyState.None;
        }

        foreach (var node in Accounts.ToList())
        {
            StartUnreadRefresh(node.Account.Id);
        }

        // Also covers removed accounts, for which nothing is queried.
        UpdateInboxUnread();

        // The settings or folders shown on the account page may have changed.
        AccountPage?.Refresh();

        // The folders or the chosen archive folder may have changed.
        ArchiveSelectedCommand.NotifyCanExecuteChanged();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Moves a per-account node below the unified inbox in step with its account node.
    /// </summary>
    /// <param name="oldIndex">The old position among the accounts.</param>
    /// <param name="newIndex">The new position among the accounts.</param>
    private void MoveInboxChild(int oldIndex, int newIndex)
    {
        if (oldIndex < UnifiedInbox.Children.Count && newIndex < UnifiedInbox.Children.Count)
        {
            UnifiedInbox.Children.Move(oldIndex, newIndex);
        }
    }

    /// <summary>
    /// Moves the account nodes into the order the database returned, so a reload never undoes a reordering.
    /// </summary>
    private void ApplyStoredAccountOrder()
    {
        var selected = SelectedNode;
        for (var target = 0; target < _accounts.Count; target++)
        {
            var current = Accounts.ToList().FindIndex(n => n.Account.Id == _accounts[target].Id);
            if (current < 0 || current == target)
            {
                continue;
            }

            Accounts.Move(current, target);
            TreeRoots.Move(1 + current, 1 + target);
            MoveInboxChild(current, target);
        }

        // Moving a container can clear the tree's selection; the selected node itself did not change.
        if (!ReferenceEquals(SelectedNode, selected))
        {
            SelectedNode = selected;
        }
    }

    /// <summary>
    /// Moves an account node to a new position in the tree and stores the new order.
    /// </summary>
    /// <param name="node">The node to move.</param>
    /// <param name="newIndex">The position among the accounts the node should end up at.</param>
    /// <returns>A task that completes when the order is saved, or the tree was restored after a failure.</returns>
    public async Task MoveAccountAsync(AccountNodeViewModel node, int newIndex)
    {
        ArgumentNullException.ThrowIfNull(node);

        var oldIndex = Accounts.IndexOf(node);
        if (oldIndex < 0)
        {
            return;
        }

        newIndex = Math.Clamp(newIndex, 0, Accounts.Count - 1);
        if (newIndex == oldIndex)
        {
            return;
        }

        var selected = SelectedNode;
        Accounts.Move(oldIndex, newIndex);
        TreeRoots.Move(1 + oldIndex, 1 + newIndex);
        MoveInboxChild(oldIndex, newIndex);
        if (!ReferenceEquals(SelectedNode, selected))
        {
            SelectedNode = selected;
        }

        var ids = Accounts.Select(a => a.Account.Id).ToList();
        var saved = false;
        await GuardedAsync("Error_ReorderAccounts", async () =>
        {
            await _dispatcher.SendAsync(new AccountCommands.ReorderAccountsCommand(ids));
            saved = true;
        });
        if (!saved)
        {
            // Show what is actually stored.
            await GuardedAsync("Error_LoadAccounts", ReloadAccountsAsync);
        }
    }

    /// <summary>
    /// Gets the nodes of the level a label or group sits in, in the order they are shown.
    /// </summary>
    /// <param name="node">The label or group node.</param>
    /// <returns>The nodes of its level, or <see langword="null"/> when the label is not in the tree.</returns>
    public IReadOnlyList<LabelTreeNode>? GetLabelSiblings(LabelTreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return _labelSection is null ? null : LabelTreeBuilder.FindParent(_labelSection, node)?.Children;
    }

    /// <summary>
    /// Moves a label or group node to a new position among the nodes of its level and stores the order.
    /// </summary>
    /// <param name="node">The label or group node to move.</param>
    /// <param name="newIndex">The position among its siblings the node should end up at.</param>
    /// <returns>A task that completes when the order is saved, or the tree was restored after a failure.</returns>
    public async Task MoveLabelAsync(LabelTreeNode node, int newIndex)
    {
        ArgumentNullException.ThrowIfNull(node);

        if (_labelReorderRunning || _labelSection is null || LabelTreeBuilder.FindParent(_labelSection, node) is not { } parent)
        {
            return;
        }

        var oldIndex = parent.Children.IndexOf(node);
        newIndex = Math.Clamp(newIndex, 0, parent.Children.Count - 1);
        if (oldIndex < 0 || newIndex == oldIndex)
        {
            return;
        }

        var selected = SelectedNode;
        parent.Children.Move(oldIndex, newIndex);
        if (!ReferenceEquals(SelectedNode, selected))
        {
            SelectedNode = selected;
        }

        // Every label is numbered by its place in the whole tree, so the order of any level follows from it.
        var ordered = LabelTreeBuilder.Labels(_labelSection).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].Label.MoveTo(i);
        }

        _labels = [.. _labels.OrderBy(l => l.SortOrder).ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)];
        var ids = ordered.Select(n => n.Label.Id).ToList();
        var saved = false;
        _labelReorderRunning = true;
        try
        {
            await GuardedAsync("Error_ReorderLabels", async () =>
            {
                await _dispatcher.SendAsync(new ReorderLabelsCommand(ids));
                saved = true;
            });
        }
        finally
        {
            _labelReorderRunning = false;
        }

        if (saved)
        {
            RebuildLabelChoices();
            RefreshMessageLabelOrder();
        }
        else
        {
            // Show what is actually stored.
            await GuardedAsync("Error_ReorderLabels", () => ReloadLabelsAsync(force: true));
        }
    }

    /// <summary>
    /// Gives the labels held by the listed messages and message windows the order now shown in the tree, and redraws
    /// their chips. The messages carry their own label objects, read before the order changed.
    /// </summary>
    private void RefreshMessageLabelOrder()
    {
        var orders = _labels.ToDictionary(l => l.Id, l => l.SortOrder);
        foreach (var item in ShownMessages())
        {
            foreach (var label in item.Message.Labels)
            {
                if (orders.TryGetValue(label.Id, out var order))
                {
                    label.MoveTo(order);
                }
            }

            item.RefreshLabels();
        }
    }

    /// <summary>
    /// Stores the expanded state of an account node after the user changed it.
    /// </summary>
    /// <param name="sender">The node.</param>
    /// <param name="e">The event arguments.</param>
    private async void OnAccountExpandedChangedAsync(object? sender, EventArgs e)
    {
        if (sender is not AccountNodeViewModel node)
        {
            return;
        }

        try
        {
            await _dispatcher.SendAsync(new AccountCommands.SetAccountExpandedCommand(node.Account.Id, node.IsExpanded));
        }
        catch (Exception ex)
        {
            // Losing the remembered state only means the node opens in its default state next time; an event handler
            // must not throw, so the failure is logged and the tree keeps working.
            _logger.LogWarning(ex, "Could not store the expanded state of an account node");
        }
    }

    /// <summary>
    /// Starts re-reading the unread counts of an account. Nothing waits for it, so lists, syncs and deletions are not
    /// held up by the badges.
    /// </summary>
    /// <param name="accountId">The account.</param>
    private void StartUnreadRefresh(Guid accountId)
    {
        _unreadTask = Task.WhenAll(_unreadTask, RefreshUnreadAsync(accountId));

        // A message read or deleted may carry labels.
        StartLabelStatsRefresh();
    }

    /// <summary>
    /// Starts re-reading the message counts of the labels; waited for together with the unread counts.
    /// </summary>
    private void StartLabelStatsRefresh()
    {
        _unreadTask = Task.WhenAll(_unreadTask, RefreshLabelStatsAsync());
    }

    /// <summary>
    /// Refreshes the list of local drafts after a compose window closed, which may have saved or removed one.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnComposeClosed(object? sender, EventArgs e)
    {
        _ = GuardedAsync("Error_LocalDrafts", RefreshLocalDraftsAsync);
    }

    /// <summary>
    /// Tells the user that the draft of a window that was already closed could not be saved.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnDraftSaveFailed(object? sender, EventArgs e)
    {
        StatusText = _localizer["Compose_DraftFailed"];
    }

    /// <summary>
    /// Refreshes the "Local drafts" node as part of a reload of the accounts. A failure is only logged: the drafts are a side
    /// feature, and the accounts and their mail must still show.
    /// </summary>
    /// <returns>A task that completes when the node is up to date or refreshing failed.</returns>
    private async Task RefreshLocalDraftsQuietlyAsync()
    {
        try
        {
            await RefreshLocalDraftsAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The local drafts could not be counted.");
        }
    }

    /// <summary>
    /// Updates the "Local drafts" node: it appears in the tree while any account has a local draft, and goes when the last
    /// one is gone. A shown page is reloaded.
    /// </summary>
    /// <returns>A task that completes when the node and the page are up to date.</returns>
    private async Task RefreshLocalDraftsAsync()
    {
        var counts = await _dispatcher.SendAsync(new GetLocalDraftCountsQuery());
        var total = Accounts.Sum(a => counts.GetValueOrDefault(a.Account.Id));
        LocalDraftsNode.Count = total;
        if (total == 0)
        {
            if (TreeRoots.Remove(LocalDraftsNode) || SelectedNode == LocalDraftsNode)
            {
                if (SelectedNode == LocalDraftsNode)
                {
                    SelectedNode = UnifiedInbox;
                }
            }

            LocalDraftsPage = null;
            return;
        }

        if (!TreeRoots.Contains(LocalDraftsNode))
        {
            // Right below the last account, above the labels.
            var lastAccount = TreeRoots.Select((n, i) => (n, i)).LastOrDefault(t => t.n is AccountNodeViewModel);
            TreeRoots.Insert(lastAccount.n is null ? 1 : lastAccount.i + 1, LocalDraftsNode);
        }

        if (LocalDraftsPage is not null)
        {
            await LoadLocalDraftsPageAsync(LocalDraftsPage);
        }
    }

    /// <summary>
    /// Shows the page of the "Local drafts" node and loads its drafts.
    /// </summary>
    /// <returns>A task that completes when the drafts are listed.</returns>
    private async Task ShowLocalDraftsPageAsync()
    {
        var page = LocalDraftsPage ??= new LocalDraftsPageViewModel(_localizer, OpenLocalDraftAsync, DeleteLocalDraftAsync);
        await LoadLocalDraftsPageAsync(page);
    }

    /// <summary>
    /// Lists the local drafts of every account on the page.
    /// </summary>
    /// <param name="page">The page.</param>
    /// <returns>A task that completes when the drafts are listed.</returns>
    private async Task LoadLocalDraftsPageAsync(LocalDraftsPageViewModel page)
    {
        var drafts = new List<Swiftlet.Domain.Drafts.LocalDraftSummary>();
        foreach (var account in Accounts.ToList())
        {
            drafts.AddRange(await _dispatcher.SendAsync(new GetLocalDraftsQuery(account.Account.Id)));
        }

        page.Load(drafts, Accounts, _timeProvider.GetLocalNow());
    }

    /// <summary>
    /// Opens a local draft in a compose window to continue writing it.
    /// </summary>
    /// <param name="row">The draft.</param>
    /// <returns>A task that completes when the window was opened.</returns>
    private async Task OpenLocalDraftAsync(LocalDraftRow row)
    {
        await GuardedAsync("Error_LocalDrafts", async () =>
        {
            var content = await _dispatcher.SendAsync(new GetLocalDraftQuery(row.Id));
            if (content is null)
            {
                // Deleted elsewhere in the meantime.
                await RefreshLocalDraftsAsync();
                return;
            }

            await _dialogs.ShowComposeAsync(
                _accounts,
                new ComposeRequest(ComposeMode.New, content.AccountId, string.Empty, string.Empty, string.Empty, null, Draft: content));
        });
    }

    /// <summary>
    /// Deletes a local draft after the user confirmed.
    /// </summary>
    /// <param name="row">The draft.</param>
    /// <returns>A task that completes when the draft was deleted or the user declined.</returns>
    private async Task DeleteLocalDraftAsync(LocalDraftRow row)
    {
        if (_dialogs.IsLocalDraftOpen(row.Id))
        {
            // The open window would save it again at the next tick.
            StatusText = _localizer["LocalDrafts_OpenInWindow"];
            return;
        }

        var confirmed = await _dialogs.ConfirmAsync(
            _localizer["LocalDrafts_DeleteTitle"],
            _localizer.Format("LocalDrafts_DeleteMessage", row.Subject),
            _localizer["LocalDrafts_Delete"]);
        if (!confirmed)
        {
            return;
        }

        await GuardedAsync("Error_LocalDrafts", async () =>
        {
            await _dispatcher.SendAsync(new DiscardDraftCommand(row.AccountId, DraftReference.ForLocal(row.Id)));
            await RefreshLocalDraftsAsync();
        });
    }

    /// <summary>
    /// Shows the overview page of the "Labels" node, keeping it when it is already shown.
    /// </summary>
    /// <param name="section">The "Labels" node.</param>
    private void ShowLabelsPage(LabelSectionNodeViewModel section)
    {
        if (LabelsPage?.Section != section)
        {
            LabelsPage = new LabelsPageViewModel(section, _localizer, ManageLabelsCommand, SelectLabelNodeCommand);
        }

        LabelsPage.Refresh();
        StartLabelStatsRefresh();
    }

    /// <summary>
    /// Selects a label node in the tree, for the rows of the labels page.
    /// </summary>
    /// <param name="node">The label node.</param>
    [RelayCommand]
    private void SelectLabelNode(LabelNodeViewModel? node)
    {
        if (node is null)
        {
            return;
        }

        if (LabelSection is { } section)
        {
            ExpandAncestors(section, node);
        }

        SelectedNode = node;
    }

    /// <summary>
    /// Expands every folded node on the way from a root of the label tree to a target, so the target is visible.
    /// </summary>
    /// <param name="root">The node to start from, expanded too when the target is below it.</param>
    /// <param name="target">The node that must become visible.</param>
    /// <returns><see langword="true"/> when the target is at or below the root.</returns>
    private static bool ExpandAncestors(LabelTreeNode root, LabelTreeNode target)
    {
        if (root == target)
        {
            return true;
        }

        foreach (var child in root.Children)
        {
            if (ExpandAncestors(child, target))
            {
                root.IsExpanded = true;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Re-reads the message counts of every label and shows them on the nodes of the label tree. Runs one at a time; a
    /// request that comes in meanwhile makes it read once more, so the last change is always shown.
    /// </summary>
    /// <returns>A task that completes when the counts are shown or the failure is logged.</returns>
    private async Task RefreshLabelStatsAsync()
    {
        lock (_labelStatsGate)
        {
            if (_labelStatsRunning)
            {
                _labelStatsAgain = true;
                return;
            }

            _labelStatsRunning = true;
        }

        try
        {
            bool again;
            do
            {
                lock (_labelStatsGate)
                {
                    _labelStatsAgain = false;
                }

                if (_labelSection is { Children.Count: > 0 })
                {
                    // Database calls complete synchronously, so they are moved off the UI thread.
                    var stats = await Task.Run(() => _dispatcher.SendAsync(new GetLabelStatsQuery()));
                    ApplyLabelStats(stats);
                }

                lock (_labelStatsGate)
                {
                    again = _labelStatsAgain;
                }
            }
            while (again);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The badges are a hint; the old ones stay, and the next reload tries again.
            _logger.LogWarning(ex, "Counting the messages of the labels failed");
        }
        finally
        {
            lock (_labelStatsGate)
            {
                _labelStatsRunning = false;
            }
        }
    }

    /// <summary>
    /// Writes label counts onto the nodes of the current label tree; a group or the section counts each message once.
    /// </summary>
    /// <param name="stats">The counts.</param>
    private void ApplyLabelStats(LabelStats stats)
    {
        if (_labelSection is null)
        {
            return;
        }

        ApplyLabelStats(_labelSection, stats);
        LabelsPage?.Refresh();
    }

    /// <summary>
    /// Writes the counts of a node and of everything below it.
    /// </summary>
    /// <param name="node">The node.</param>
    /// <param name="stats">The counts.</param>
    private static void ApplyLabelStats(LabelTreeNode node, LabelStats stats)
    {
        var count = stats.CountDistinct(LabelTreeBuilder.Labels(node).Select(n => n.Label.Id));
        node.TotalCount = count.Total;
        node.UnreadCount = count.Unread;
        foreach (var child in node.Children)
        {
            ApplyLabelStats(child, stats);
        }
    }

    /// <summary>
    /// Re-reads the unread counts of an account and shows them in the tree.
    /// </summary>
    /// <param name="accountId">The account.</param>
    /// <returns>A task that completes when the counts are shown or the failure is logged.</returns>
    private async Task RefreshUnreadAsync(Guid accountId)
    {
        int version;
        lock (_unreadVersions)
        {
            version = _unreadVersions.GetValueOrDefault(accountId) + 1;
            _unreadVersions[accountId] = version;
        }

        try
        {
            // Database calls complete synchronously, so they are moved off the UI thread.
            var counts = await Task.Run(() => _dispatcher.SendAsync(new GetUnreadCountsQuery(accountId)));

            // The application continues on the UI thread; the lock matters where there is none (tests).
            lock (_unreadVersions)
            {
                if (_unreadVersions[accountId] != version)
                {
                    // A later change asked again; its answer is the current one.
                    return;
                }

                foreach (var folder in Accounts.Where(a => a.Account.Id == accountId).SelectMany(a => a.Folders))
                {
                    folder.UnreadCount = counts.GetValueOrDefault(folder.Folder.Id);
                }

                UpdateInboxUnread();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The badges are a hint; the old ones stay, and the next reload tries again.
            using var logScope = _logger.BeginMailScope(AccountName(accountId));
            _logger.LogWarning(ex, "Counting unread messages of account {AccountId} failed", accountId);
        }
    }

    /// <summary>
    /// Shows each account's inbox count on the account, and their sum on the unified inbox.
    /// </summary>
    private void UpdateInboxUnread()
    {
        foreach (var account in Accounts)
        {
            account.UnreadCount = account.Folders
                .Where(f => f.Folder.Role == FolderRole.Inbox)
                .Sum(f => f.UnreadCount);
        }

        foreach (var child in UnifiedInbox.Children)
        {
            child.UnreadCount = child.AccountNode.UnreadCount;
        }

        UnifiedInbox.UnreadCount = Accounts.Sum(a => a.UnreadCount);

        // Raised even when the total is unchanged, because the counts of the single accounts may differ.
        UnreadChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Replaces the label nodes at the end of the tree when the labels changed, keeping a selected label selected.
    /// </summary>
    /// <param name="force">Whether to rebuild the nodes even when the labels look unchanged.</param>
    /// <returns>A task that completes when the label nodes are up to date.</returns>
    private async Task ReloadLabelsAsync(bool force = false)
    {
        if (_labelReorderRunning && !force)
        {
            // The order on screen is the newer one; a failed save forces a reload afterwards.
            return;
        }

        var labels = await _dispatcher.SendAsync(new GetLabelsQuery());
        _labels = labels;
        RebuildLabelChoices();
        var current = _labelSection is null ? [] : LabelTreeBuilder.Labels(_labelSection).ToList();
        if (!force && _labelSection is not null && current.Select(n => (n.Label.Id, n.Name, n.Color, n.Label.SortOrder)).OrderBy(t => t.Id)
            .SequenceEqual(labels.Select(l => (l.Id, l.Name, l.Color, l.SortOrder)).OrderBy(t => t.Id)))
        {
            return;
        }

        var selectedLabelId = (SelectedNode as LabelNodeViewModel)?.Label.Id;
        var sectionSelected = SelectedNode is LabelSectionNodeViewModel;
        if (_labelSection is not null)
        {
            TreeRoots.Remove(_labelSection);
            _labelSection = null;
        }

        // The section stays without labels: its menu opens the label manager, and with no child the tree draws no arrow.
        var section = LabelTreeBuilder.Build(labels, _localizer["Labels_TreeHeader"], _sidebarTreeState?.CollapsedLabelGroups ?? new HashSet<string>());
        SubscribeLabelExpansion(section);
        _labelSection = section;

        // The label section is always the last root.
        TreeRoots.Add(section);

        if (selectedLabelId is { } id)
        {
            // A label that no longer exists leaves no selection, which the caller replaces with the unified inbox.
            SelectedNode = LabelNodes.FirstOrDefault(n => n.Label.Id == id);
        }
        else if (sectionSelected)
        {
            // The overview page stays up; it now belongs to the new section node.
            SelectedNode = section;
        }
        else if (SelectedNode is LabelGroupNodeViewModel)
        {
            SelectedNode = null;
        }

        // The new nodes know no counts yet.
        StartLabelStatsRefresh();
    }

    /// <summary>
    /// Remembers that the user folded or unfolded the unified inbox.
    /// </summary>
    /// <param name="sender">The node.</param>
    /// <param name="e">The changed property.</param>
    private void OnUnifiedInboxPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(UnifiedInboxNodeViewModel.IsExpanded) || _sidebarTreeState is null)
        {
            return;
        }

        try
        {
            _sidebarTreeState.SetUnifiedInboxCollapsed(!UnifiedInbox.IsExpanded);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A fold state that cannot be saved is a nuisance, not an error to show.
            _logger.LogWarning(ex, "Could not save the folded state of the unified inbox.");
        }
    }

    /// <summary>
    /// Makes every node of a label tree save its folded state when the user changes it.
    /// </summary>
    /// <param name="node">The node to start at.</param>
    private void SubscribeLabelExpansion(LabelTreeNode node)
    {
        node.ExpandedChanged += OnLabelNodeExpandedChanged;
        foreach (var child in node.Children)
        {
            SubscribeLabelExpansion(child);
        }
    }

    /// <summary>
    /// Remembers that the user folded or unfolded a node of the label tree.
    /// </summary>
    /// <param name="sender">The node.</param>
    /// <param name="e">The event arguments.</param>
    private void OnLabelNodeExpandedChanged(object? sender, EventArgs e)
    {
        if (sender is not LabelTreeNode node || _sidebarTreeState is null)
        {
            return;
        }

        try
        {
            _sidebarTreeState.SetLabelGroupCollapsed(node.Path, !node.IsExpanded);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A fold state that cannot be saved is a nuisance, not an error to show.
            _logger.LogWarning(ex, "Could not save the folded state of a label group.");
        }
    }

    /// <summary>
    /// Loads the messages for a tree selection and shows them.
    /// </summary>
    /// <param name="node">The selected node.</param>
    /// <param name="keepLoaded">
    /// <see langword="true"/> for a refresh of the same view: the pages already loaded by scrolling are fetched again, so the list is not cut back to the first page.
    /// </param>
    /// <returns>A task that completes when the list has been replaced.</returns>
    private async Task LoadMessagesAsync(object? node, bool keepLoaded = false)
    {
        var version = ++_loadVersion;
        _shownSearch = null;
        _requestedSearch = null;
        ReplaceSearchCancellation();
        if (node is not AccountNodeViewModel)
        {
            AccountPage = null;
        }

        if (node is not LabelSectionNodeViewModel)
        {
            LabelsPage = null;
        }

        if (node is not LocalDraftsNodeViewModel)
        {
            LocalDraftsPage = null;
        }

        if (node is not (FolderNodeViewModel or UnifiedInboxNodeViewModel or UnifiedInboxAccountNodeViewModel or LabelNodeViewModel))
        {
            _hasMore = false;
            ReplaceMessages([]);
            ListEmptyState = Accounts.Count == 0 ? EmptyState.NoAccounts : EmptyState.None;
            if (node is AccountNodeViewModel account)
            {
                await ShowAccountPageAsync(account);
            }
            else if (node is LabelSectionNodeViewModel section)
            {
                ShowLabelsPage(section);
            }
            else if (node is LocalDraftsNodeViewModel)
            {
                await GuardedAsync("Error_LocalDrafts", ShowLocalDraftsPageAsync);
            }

            return;
        }

        var take = keepLoaded ? Math.Max(PageSize, Messages.Count) : PageSize;
        if (!keepLoaded)
        {
            ListEmptyState = EmptyState.None;
        }

        await GuardedAsync("Error_LoadMessages", async () =>
        {
            var messages = await FetchPageAsync(node, null, 0, take);
            if (version == _loadVersion)
            {
                _hasMore = messages.Count >= take;
                ReplaceMessages(messages);
                ShowEmptyState();
            }
        });
    }

    /// <summary>
    /// Shows the page of an account, keeping it when it is already shown, and loads what it displays.
    /// </summary>
    /// <param name="node">The account node.</param>
    /// <returns>A task that completes when the page is up to date or the failure is reported.</returns>
    private async Task ShowAccountPageAsync(AccountNodeViewModel node)
    {
        var page = AccountPage;
        if (page?.Node != node)
        {
            page = new AccountPageViewModel(node, _localizer, SyncAccountCommand, EditAccountCommand, ReauthenticateAccountCommand, DeleteAccountCommand);
            AccountPage = page;
        }

        var version = _loadVersion;
        await GuardedAsync("Error_AccountPage", async () =>
        {
            await LoadSyncStatusAsync(page);

            // Database calls complete synchronously, so they are moved off the UI thread.
            var counts = await Task.Run(() => _dispatcher.SendAsync(new GetFolderMessageCountsQuery(node.Account.Id)));
            if (version == _loadVersion)
            {
                // Otherwise a newer load asked again, or another node was selected meanwhile.
                page.SetCounts(counts);
            }
        });
    }

    /// <summary>
    /// Reads the sync status of the account of a page and shows it.
    /// </summary>
    /// <param name="page">The page.</param>
    /// <returns>A task that completes when the status is shown.</returns>
    private async Task LoadSyncStatusAsync(AccountPageViewModel page)
    {
        page.SetStatus(await _dispatcher.SendAsync(new GetAccountSyncStatusQuery(page.Node.Account.Id)));
    }

    /// <summary>
    /// Says why the list is empty, if it is; call it only after the list shows the complete result of a view or search.
    /// </summary>
    private void ShowEmptyState()
    {
        if (Accounts.Count == 0)
        {
            ListEmptyState = EmptyState.NoAccounts;
        }
        else if (Messages.Count > 0)
        {
            ListEmptyState = EmptyState.None;
        }
        else
        {
            ListEmptyState = _shownSearch is null ? EmptyState.EmptyView : EmptyState.NoSearchResults;
        }
    }

    /// <summary>
    /// Loads the next page of the current view and appends it to the list; does nothing when everything is listed or a load is running.
    /// </summary>
    /// <returns>A task that completes when the page has been appended.</returns>
    [RelayCommand]
    public async Task LoadMoreAsync()
    {
        if (!_hasMore || _isLoadingMore)
        {
            return;
        }

        var node = SelectedNode;
        var search = _shownSearch;
        var version = _loadVersion;
        // A listed message that was read or unstarred since no longer matches such a search, so it must not be skipped over.
        var skip = Messages.Count(m =>
            (search is not { UnreadOnly: true } || m.IsUnread) && (search is not { FlaggedOnly: true } || m.IsFlagged));
        _isLoadingMore = true;
        try
        {
            await GuardedAsync("Error_LoadMessages", async () =>
            {
                var page = await FetchPageAsync(node, search, skip, PageSize);

                // A newer load (another folder, a search, a refresh) owns the list now; its result replaces this page.
                if (version != _loadVersion)
                {
                    return;
                }

                _hasMore = page.Count >= PageSize;
                var listed = Messages.Select(m => m.Id).ToHashSet();
                foreach (var message in page.Where(m => listed.Add(m.Id)))
                {
                    var item = CreateItem(message);
                    ApplyAccountTag(item);
                    Messages.Add(item);
                }
            });
        }
        finally
        {
            _isLoadingMore = false;
        }
    }

    /// <summary>
    /// Fetches one page of the messages of a view.
    /// </summary>
    /// <param name="node">The selected node.</param>
    /// <param name="search">The search to page through, or <see langword="null"/> to list the node's messages.</param>
    /// <param name="skip">The number of messages to skip.</param>
    /// <param name="take">The maximum number of messages to return.</param>
    /// <param name="cancellationToken">Cancels a search query that was replaced.</param>
    /// <returns>The messages, newest first.</returns>
    private async Task<IReadOnlyList<MailMessage>> FetchPageAsync(object? node, MessageSearchCriteria? search, int skip, int take, CancellationToken cancellationToken = default)
    {
        if (search is not null)
        {
            return await _dispatcher.SendAsync(new SearchMessagesQuery(search, skip, take), cancellationToken);
        }

        return node switch
        {
            UnifiedInboxNodeViewModel => await _dispatcher.SendAsync(new GetUnifiedInboxQuery(skip, take), cancellationToken),
            UnifiedInboxAccountNodeViewModel { InboxFolder: { } inbox } => await _dispatcher.SendAsync(new GetMessagesQuery(inbox.Folder.AccountId, inbox.Folder.Id, skip, take), cancellationToken),
            LabelNodeViewModel label => await _dispatcher.SendAsync(new GetMessagesByLabelQuery(label.Label.Id, skip, take), cancellationToken),
            FolderNodeViewModel folder => await _dispatcher.SendAsync(new GetMessagesQuery(folder.Folder.AccountId, folder.Folder.Id, skip, take), cancellationToken),
            _ => [],
        };
    }

    /// <summary>
    /// Creates the list item of a message.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <returns>The new item.</returns>
    private MessageItemViewModel CreateItem(MailMessage message)
    {
        return new MessageItemViewModel(
            message,
            OpenAttachmentAsync,
            SaveAttachmentAsync,
            _localizer,
            RememberRemoteImagesAsync,
            _timeProvider,
            _contacts,
            _addressActions)
        {
            IsDarkTheme = _colorMode?.IsHtmlMailDark ?? false,
        };
    }

    /// <summary>
    /// Marks a listed message with its account when the list can mix accounts: the unified inbox, a label or a search
    /// across all accounts, and only while there is more than one account.
    /// </summary>
    /// <param name="item">The item.</param>
    private void ApplyAccountTag(MessageItemViewModel item)
    {
        var mixed = _shownSearch is { } search
            ? search.AccountId is null && search.FolderId is null
            : SelectedNode is UnifiedInboxNodeViewModel or LabelNodeViewModel;
        item.ShowAccount(mixed && _accounts.Count > 1
            ? _accounts.FirstOrDefault(a => a.Id == item.Message.AccountId)
            : null);
    }

    /// <summary>
    /// Replaces the message list, keeping the current selection when the message is still listed.
    /// </summary>
    /// <param name="messages">The new messages.</param>
    private void ReplaceMessages(IReadOnlyList<MailMessage> messages)
    {
        // Items of messages that are still listed are kept (and updated) rather than recreated: replacing the selected
        // item would reload the web view, refetch inline images and drop per-message state on every periodic refresh.
        var existing = new Dictionary<Guid, MessageItemViewModel>();
        foreach (var item in Messages)
        {
            existing[item.Id] = item;
        }

        var target = new List<MessageItemViewModel>(messages.Count);
        foreach (var message in messages)
        {
            if (existing.TryGetValue(message.Id, out var kept))
            {
                kept.Update(message);
                target.Add(kept);
            }
            else
            {
                target.Add(CreateItem(message));
            }
        }

        UpdateMessageWindows(messages);

        // Kept items too: the same message may come from a view that marked accounts differently.
        foreach (var item in target)
        {
            ApplyAccountTag(item);
        }

        if (SelectedMessage is { } selected && !target.Contains(selected))
        {
            SelectedMessage = null;
        }

        var keep = target.ToHashSet();
        for (var i = Messages.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(Messages[i]))
            {
                Messages.RemoveAt(i);
            }
        }

        for (var i = 0; i < target.Count; i++)
        {
            if (i < Messages.Count && ReferenceEquals(Messages[i], target[i]))
            {
                continue;
            }

            var current = Messages.IndexOf(target[i]);
            if (current >= 0)
            {
                Messages.Move(current, i);
            }
            else
            {
                Messages.Insert(i, target[i]);
            }
        }

        RefreshNewMailBar();
    }

    /// <summary>
    /// Updates the new mail bar after the list or a read state changed: messages that were read, deleted, moved or
    /// searched away no longer count, and stepping needs at least two new messages, so fewer end it.
    /// </summary>
    private void RefreshNewMailBar()
    {
        if (NewMail is not { } navigator)
        {
            return;
        }

        if (navigator.Count < 2)
        {
            NewMail = null;
        }
        else
        {
            navigator.Refresh();
        }
    }

    /// <summary>
    /// Gets the account a tree selection belongs to.
    /// </summary>
    /// <param name="node">The selected node.</param>
    /// <returns>The account identifier, or <see langword="null"/> when nothing or a cross-account node (unified inbox, label) is selected.</returns>
    private static Guid? ScopeAccountId(object? node)
    {
        return node switch
        {
            FolderNodeViewModel folder => folder.Account.Id,
            AccountNodeViewModel account => account.Account.Id,
            UnifiedInboxAccountNodeViewModel child => child.Account.Id,
            _ => null,
        };
    }

    /// <summary>
    /// Logs which account, folder, view or label was selected.
    /// </summary>
    /// <param name="node">The selected tree node.</param>
    private void LogSelectedNode(object? node)
    {
        var (account, folder) = node switch
        {
            FolderNodeViewModel selected => (selected.Account.EmailAddress, selected.Folder.FullName),
            AccountNodeViewModel selected => (selected.Account.EmailAddress, null),
            UnifiedInboxAccountNodeViewModel selected => (selected.Account.EmailAddress, selected.InboxFolder?.Folder.FullName),
            _ => (null, (string?)null),
        };
        var target = node switch
        {
            FolderNodeViewModel => "folder",
            AccountNodeViewModel => "account",
            UnifiedInboxNodeViewModel => "all inboxes",
            UnifiedInboxAccountNodeViewModel => "account inbox",
            LabelNodeViewModel selected => $"label {selected.Label.Name}",
            _ => "nothing",
        };
        using var logScope = _logger.BeginMailScope(account, folder);
        _logger.LogInformation("Selected {Node}", target);
    }

    /// <summary>
    /// Tags the log lines about a message with its account and folder.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <returns>The scope to dispose.</returns>
    private IDisposable? BeginMessageScope(MessageItemViewModel message)
    {
        return _logger.BeginMailScope(AccountName(message.Message.AccountId), FolderName(message.Message.FolderId));
    }

    /// <summary>
    /// Names an account for the log.
    /// </summary>
    /// <param name="accountId">The account identifier.</param>
    /// <returns>The email address, or the identifier if the account is not loaded.</returns>
    private string AccountName(Guid accountId)
    {
        return _accounts.FirstOrDefault(a => a.Id == accountId)?.EmailAddress ?? accountId.ToString();
    }

    /// <summary>
    /// Names a folder for the log.
    /// </summary>
    /// <param name="folderId">The folder identifier.</param>
    /// <returns>The full folder name, or the identifier if the folder is not in the tree.</returns>
    private string FolderName(Guid folderId)
    {
        return Accounts.SelectMany(a => a.Folders).FirstOrDefault(f => f.Folder.Id == folderId)?.Folder.FullName
            ?? folderId.ToString();
    }

    /// <summary>
    /// Runs an action and shows any failure in the status line instead of letting it escape to the UI thread.
    /// </summary>
    /// <param name="failureKey">The resource key of the text preceding the error message.</param>
    /// <param name="action">The action to run.</param>
    /// <returns>A task that completes when the action has finished or failed.</returns>
    private async Task GuardedAsync(string failureKey, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // This is the UI boundary: report the failure to the user rather than crashing the application.
            _logger.LogError(ex, "{Operation} failed", failureKey);
            StatusText = _localizer.Format("Error_Format", _localizer[failureKey], ex.Message);
        }
    }
}
