using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Swiftlet.Application.Ai;
using Swiftlet.Application.Messages;
using Swiftlet.Desktop.Formatting;
using Swiftlet.Desktop.Localization;
using Swiftlet.Desktop.Services;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Desktop.ViewModels.Ai;

/// <summary>
/// The AI panel of the reading pane: it summarizes or translates the shown message when the user asks. The request is an
/// <see cref="AiJob"/> that runs apart from the panel: showing another message closes the panel but does not stop the
/// request, and showing the message again opens the panel with the job, running or ended. Only the user (stop, close) or
/// a deleted message or a lost service ends a request. When there is no job and a translation of the new message into
/// the language of the interface is already kept, the panel opens with it. Opening it that way never asks a service.
/// </summary>
public sealed partial class AiAssistViewModel : ObservableObject, IDisposable
{
    /// <summary>
    /// The request dispatcher.
    /// </summary>
    private readonly IRequestDispatcher _dispatcher;

    /// <summary>
    /// The dialog service, used for the clipboard.
    /// </summary>
    private readonly IDialogService _dialogs;

    /// <summary>
    /// The localizer.
    /// </summary>
    private readonly ILocalizer _localizer;

    /// <summary>
    /// The AI settings, which decide whether the actions are offered.
    /// </summary>
    private readonly IAiSettings _settings;

    /// <summary>
    /// Brings settings changes to the UI thread.
    /// </summary>
    private readonly IUiThread _uiThread;

    /// <summary>
    /// The logger, if any.
    /// </summary>
    private readonly ILogger? _logger;

    /// <summary>
    /// Runs the requests, apart from the panel.
    /// </summary>
    private readonly AiJobRegistry _registry;

    /// <summary>
    /// The registry this view model made for itself, to be disposed with it; <see langword="null"/> when it was given one.
    /// </summary>
    private readonly AiJobRegistry? _ownedRegistry;

    /// <summary>
    /// The request whose answer the panel shows.
    /// </summary>
    private AiJob? _job;

    /// <summary>
    /// The shown message.
    /// </summary>
    private MailMessage? _message;

    /// <summary>
    /// The task of the open panel.
    /// </summary>
    private AiMessageTask _task;

    /// <summary>
    /// Counts what makes a lookup of a kept translation obsolete, so a late result is ignored.
    /// </summary>
    private int _lookupGeneration;

    /// <summary>
    /// Serializes copying a request into the panel and reading the remarks, because a request that ended may report on
    /// another thread than the one that stopped it.
    /// </summary>
    private readonly Lock _noticeGate = new();

    /// <summary>
    /// The key of the notice shown, so it can follow the language.
    /// </summary>
    private readonly List<AiNotice> _notices = [];

    /// <summary>
    /// The problem shown, kept so it can follow the language.
    /// </summary>
    private Func<string>? _error;

    /// <summary>
    /// How many pieces of an HTML translation stayed in their language.
    /// </summary>
    private int _untranslated;

    /// <summary>
    /// The message the answer is about.
    /// </summary>
    private Guid? _resultMessageId;

    /// <summary>
    /// Initializes a new instance of the <see cref="AiAssistViewModel"/> class.
    /// </summary>
    /// <param name="dispatcher">The request dispatcher.</param>
    /// <param name="dialogs">The dialog service.</param>
    /// <param name="localizer">The localizer.</param>
    /// <param name="settings">The AI settings.</param>
    /// <param name="uiThread">The UI thread marshaller.</param>
    /// <param name="logger">The logger; optional.</param>
    /// <param name="tracker">Shows running requests in the status line; optional, used only without a registry.</param>
    /// <param name="registry">Runs the requests; optional, the view model then runs its own.</param>
    public AiAssistViewModel(
        IRequestDispatcher dispatcher,
        IDialogService dialogs,
        ILocalizer localizer,
        IAiSettings settings,
        IUiThread uiThread,
        ILogger<AiAssistViewModel>? logger = null,
        AiActivityTracker? tracker = null,
        AiJobRegistry? registry = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _dispatcher = dispatcher;
        _dialogs = dialogs;
        _localizer = localizer;
        _settings = settings;
        _uiThread = uiThread;
        _logger = logger;
        _registry = registry ?? (_ownedRegistry = new AiJobRegistry(dispatcher, localizer, settings, uiThread, tracker));
        ReadAvailability();
        settings.AiChanged += OnSettingsChanged;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="AiAssistViewModel"/> class that shares the services of another one.
    /// </summary>
    /// <param name="other">The view model whose services are used.</param>
    private AiAssistViewModel(AiAssistViewModel other)
    {
        _dispatcher = other._dispatcher;
        _dialogs = other._dialogs;
        _localizer = other._localizer;
        _settings = other._settings;
        _uiThread = other._uiThread;
        _logger = other._logger;
        _registry = other._registry;
        ReadAvailability();
        _settings.AiChanged += OnSettingsChanged;
    }

    /// <summary>
    /// Gets or sets a value indicating whether summarizing is offered.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SummarizeCommand))]
    public partial bool CanSummarize { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether translating is offered.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TranslateCommand))]
    public partial bool CanTranslate { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether classifying messages is offered.
    /// </summary>
    [ObservableProperty]
    public partial bool CanClassify { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the panel is shown.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsTextResult), nameof(ShowsHtmlResult))]
    public partial bool IsOpen { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether a request is running.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWaiting), nameof(IsProgressVisible), nameof(ShowsTextResult))]
    [NotifyCanExecuteChangedFor(nameof(StopCommand), nameof(RegenerateCommand), nameof(ToggleOriginalCommand))]
    public partial bool IsRunning { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the request waits for a free place, because others are running.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWaiting))]
    public partial bool IsQueued { get; set; }

    /// <summary>
    /// Gets or sets the answer received so far.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWaiting), nameof(HasText), nameof(ShowsTextResult))]
    [NotifyCanExecuteChangedFor(nameof(CopyCommand), nameof(ToggleOriginalCommand))]
    public partial string Text { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the translated message as HTML, or <see langword="null"/> for a plain answer.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsTextResult), nameof(ShowsHtmlResult))]
    [NotifyCanExecuteChangedFor(nameof(ToggleOriginalCommand))]
    public partial string? ResultHtml { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the message itself is shown instead of the answer.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsTextResult), nameof(ShowsHtmlResult), nameof(ToggleOriginalText))]
    public partial bool ShowOriginal { get; set; }

    /// <summary>
    /// Gets the message the answer is about, or <see langword="null"/> when the panel is closed.
    /// </summary>
    public Guid? ResultMessageId
    {
        get => _resultMessageId;
        private set => SetProperty(ref _resultMessageId, value);
    }

    /// <summary>
    /// Gets or sets how many pieces of an HTML translation are done.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProgressVisible), nameof(ProgressText))]
    public partial int ProgressDone { get; set; }

    /// <summary>
    /// Gets or sets how many pieces an HTML translation has.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProgressVisible), nameof(ProgressText), nameof(ShowsTextResult))]
    public partial int ProgressTotal { get; set; }

    /// <summary>
    /// Gets or sets the language of the answer.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEnglish), nameof(IsChinese), nameof(IsTraditionalChinese))]
    public partial AiLanguage Language { get; set; }

    /// <summary>
    /// Gets the title of the panel.
    /// </summary>
    public string Title => _task == AiMessageTask.Summarize
        ? _localizer["Ai_SummaryTitle"]
        : _localizer["Ai_TranslationTitle"];

    /// <summary>
    /// Gets a value indicating whether the answer takes the place of the body as text. Until there is text to show, and
    /// while a translation by pieces is under way, the message stays on screen (a problem is told in the panel).
    /// </summary>
    public bool ShowsTextResult => IsOpen && !ShowOriginal && ResultHtml is null
        && HasText
        && !(IsRunning && ProgressTotal > 0);

    /// <summary>
    /// Gets a value indicating whether the translated message takes the place of the body.
    /// </summary>
    public bool ShowsHtmlResult => IsOpen && !ShowOriginal && ResultHtml is not null;

    /// <summary>
    /// Gets a value indicating whether the progress of an HTML translation is shown.
    /// </summary>
    public bool IsProgressVisible => IsRunning && ProgressTotal > 0;

    /// <summary>
    /// Gets how far an HTML translation has come.
    /// </summary>
    public string ProgressText => _localizer.Format("Ai_TranslatingProgress", ProgressDone, ProgressTotal);

    /// <summary>
    /// Gets the text of the button that switches between the answer and the message.
    /// </summary>
    public string ToggleOriginalText => ShowOriginal ? _localizer["Ai_ShowResult"] : _localizer["Ai_ShowOriginal"];

    /// <summary>
    /// Gets a value indicating whether a request runs, no longer waiting for a free place, and nothing has arrived yet.
    /// </summary>
    public bool IsWaiting => IsRunning && !IsQueued && Text.Length == 0;

    /// <summary>
    /// Gets a value indicating whether there is text to show.
    /// </summary>
    public bool HasText => Text.Length > 0;

    /// <summary>
    /// Gets or sets a value indicating whether the answer is in English; choosing it asks again.
    /// </summary>
    public bool IsEnglish
    {
        get => Language == AiLanguage.English;
        set => ChooseLanguage(value, AiLanguage.English);
    }

    /// <summary>
    /// Gets or sets a value indicating whether the answer is in Simplified Chinese; choosing it asks again.
    /// </summary>
    public bool IsChinese
    {
        get => Language == AiLanguage.SimplifiedChinese;
        set => ChooseLanguage(value, AiLanguage.SimplifiedChinese);
    }

    /// <summary>
    /// Gets or sets a value indicating whether the answer is in Traditional Chinese; choosing it asks again.
    /// </summary>
    public bool IsTraditionalChinese
    {
        get => Language == AiLanguage.TraditionalChinese;
        set => ChooseLanguage(value, AiLanguage.TraditionalChinese);
    }

    /// <summary>
    /// Gets the remarks about the answer, or <see langword="null"/>.
    /// </summary>
    public string? NoticeText
    {
        get
        {
            lock (_noticeGate)
            {
                return _notices.Count == 0 && _untranslated == 0
                    ? null
                    : string.Join(
                        ' ',
                        _notices.Select(notice => notice switch
                        {
                            AiNotice.InputTruncated => _localizer["Ai_InputTruncated"],
                            AiNotice.OutputTruncated => _localizer["Ai_OutputTruncated"],
                            _ => _localizer["Ai_Stopped"],
                        }).Concat(_untranslated > 0 ? [_localizer.Format("Ai_PartlyTranslated", _untranslated)] : []));
            }
        }
    }

    /// <summary>
    /// Gets the problem of the last request, or <see langword="null"/>.
    /// </summary>
    public string? ErrorText => _error?.Invoke();

    /// <summary>
    /// Gets the latest request, so tests can wait for it.
    /// </summary>
    internal Task Running { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Gets the latest lookup of a kept translation, so tests can wait for it.
    /// </summary>
    internal Task Lookup { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Creates a panel of its own for a window that shows one message, so it does not follow the selection of the list.
    /// The caller disposes it.
    /// </summary>
    /// <returns>The new view model.</returns>
    public AiAssistViewModel CreateForWindow()
    {
        return new AiAssistViewModel(this);
    }

    /// <summary>
    /// Follows the selection of the message list.
    /// </summary>
    /// <param name="message">The selected message, if any.</param>
    public void Show(MailMessage? message)
    {
        if (message?.Id == _message?.Id)
        {
            // The same message, possibly read again by a refresh: the panel stays.
            _message = message;
            return;
        }

        // The panel lets go of the request without stopping it, so it can be picked up again when the message is shown.
        Detach();
        Reset();
        _message = message;
        SummarizeCommand.NotifyCanExecuteChanged();
        TranslateCommand.NotifyCanExecuteChanged();
        if (message is null)
        {
            return;
        }

        if (_registry.Find(message.Id) is { } job && IsAvailable(job.Operation))
        {
            Attach(job);
        }
        else if (CanTranslate)
        {
            Lookup = ShowKeptTranslationAsync(message);
        }
    }

    /// <summary>
    /// Re-reads the texts built by this view model after the language changed.
    /// </summary>
    public void RefreshLanguage()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(NoticeText));
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(ToggleOriginalText));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _settings.AiChanged -= OnSettingsChanged;
        Detach();
        _ownedRegistry?.Dispose();
    }

    /// <summary>
    /// Summarizes the shown message.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRunSummary))]
    private void Summarize()
    {
        Open(AiMessageTask.Summarize);
    }

    /// <summary>
    /// Translates the shown message.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRunTranslation))]
    private void Translate()
    {
        Open(AiMessageTask.Translate);
    }

    /// <summary>
    /// Stops the running request and keeps what arrived.
    /// </summary>
    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Stop()
    {
        _job?.Stop(withNotice: true);
    }

    /// <summary>
    /// Asks again, ignoring the kept answer.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRegenerate))]
    private void Regenerate()
    {
        Start(fresh: true);
    }

    /// <summary>
    /// Copies the answer.
    /// </summary>
    /// <returns>A task that completes when the text is copied or the failure is shown.</returns>
    [RelayCommand(CanExecute = nameof(HasText))]
    private async Task CopyAsync()
    {
        try
        {
            await _dialogs.CopyTextAsync(Text);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // This is the UI boundary: a clipboard another program holds must not crash the app.
            _logger?.LogWarning(ex, "The AI answer could not be copied");
            var message = ex.Message;
            SetError(() => message);
        }
    }

    /// <summary>
    /// Switches between the answer and the message itself, without stopping a running request.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanToggleOriginal))]
    private void ToggleOriginal()
    {
        ShowOriginal = !ShowOriginal;
    }

    /// <summary>
    /// Stops the request, forgets it and hides the panel.
    /// </summary>
    [RelayCommand]
    private void Close()
    {
        var job = _job;
        Detach();
        if (job is not null)
        {
            _registry.Dismiss(job);
        }

        Reset();
    }

    /// <summary>
    /// Gets a value indicating whether the view can switch between the answer and the message: only once the answer is
    /// complete (or was stopped), not while it is still being written.
    /// </summary>
    private bool CanToggleOriginal => !IsRunning && (HasText || ResultHtml is not null);

    /// <summary>
    /// Gets a value indicating whether a summary can be started.
    /// </summary>
    private bool CanRunSummary => CanSummarize && _message is not null;

    /// <summary>
    /// Gets a value indicating whether a translation can be started.
    /// </summary>
    private bool CanRunTranslation => CanTranslate && _message is not null;

    /// <summary>
    /// Gets a value indicating whether the answer can be asked for again.
    /// </summary>
    private bool CanRegenerate => !IsRunning;

    /// <summary>
    /// Opens the panel for a task, in the language of the interface.
    /// </summary>
    /// <param name="task">The task.</param>
    private void Open(AiMessageTask task)
    {
        if (!IsOpen)
        {
            Language = AiLanguages.FromCultureName(_localizer.Language);
        }

        _task = task;
        IsOpen = true;
        OnPropertyChanged(nameof(Title));
        Start(fresh: false);
    }

    /// <summary>
    /// Opens the panel with the kept translation of a message into the language of the interface, if there is one and
    /// nothing else happened in the meantime. The answer is put into the panel directly, not asked for as a translation,
    /// so showing a message can never send it anywhere.
    /// </summary>
    /// <param name="message">The message that is now shown.</param>
    /// <returns>A task that completes when the translation is shown or there is none to show.</returns>
    private async Task ShowKeptTranslationAsync(MailMessage message)
    {
        var generation = _lookupGeneration;
        var language = AiLanguages.FromCultureName(_localizer.Language);
        AiResult? kept;
        try
        {
            // Off the UI thread: reading the database blocks, and this runs for every message the user looks at.
            var query = new GetKeptTranslationQuery(message.AccountId, message.Id, language);
            kept = await Task.Run(() => _dispatcher.SendAsync(query));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The message itself is shown and the user asked for nothing, so there is nothing to report to them.
            _logger?.LogWarning(ex, "A kept translation could not be looked up");
            return;
        }

        if (kept is null || generation != _lookupGeneration || !CanTranslate)
        {
            return;
        }

        Clear();
        _task = AiMessageTask.Translate;
        Language = language;
        OnPropertyChanged(nameof(Title));
        IsOpen = true;
        ResultMessageId = message.Id;
        _untranslated = kept.Untranslated;
        if (kept.IsInputTruncated)
        {
            _notices.Add(AiNotice.InputTruncated);
        }

        if (kept.IsOutputTruncated)
        {
            _notices.Add(AiNotice.OutputTruncated);
        }

        OnPropertyChanged(nameof(NoticeText));

        // The HTML first, so the text of a translation with a layout is never shown in its place.
        ResultHtml = kept.Html;
        Text = kept.Text;
    }

    /// <summary>
    /// Switches the answer language when a language button is ticked.
    /// </summary>
    /// <param name="ticked">The new state of the button.</param>
    /// <param name="language">The language of the button.</param>
    private void ChooseLanguage(bool ticked, AiLanguage language)
    {
        if (ticked && Language != language)
        {
            Language = language;
            if (IsOpen)
            {
                Start(fresh: false);
            }
        }
    }

    /// <summary>
    /// Starts a request for the shown message and shows it; the request of an earlier answer for the message is replaced,
    /// while one that already does the same is joined.
    /// </summary>
    /// <param name="fresh">Whether to ignore the kept answer.</param>
    private void Start(bool fresh)
    {
        Detach();
        Clear();
        if (_message is not { } message)
        {
            return;
        }

        Attach(_registry.Start(message.AccountId, message.Id, _task, Language, fresh));
    }

    /// <summary>
    /// Shows a request in the panel and follows it from now on.
    /// </summary>
    /// <param name="job">The request.</param>
    private void Attach(AiJob job)
    {
        _job = job;
        _task = job.Operation;
        Language = job.Language;
        OnPropertyChanged(nameof(Title));
        IsOpen = true;
        ResultMessageId = job.MessageId;
        Running = job.Completion;
        job.Changed += OnJobChanged;
        Mirror(job);
    }

    /// <summary>
    /// Lets go of the request the panel shows, without stopping it, and discards a lookup still under way.
    /// </summary>
    private void Detach()
    {
        _lookupGeneration++;
        if (_job is { } job)
        {
            job.Changed -= OnJobChanged;
            _job = null;
        }
    }

    /// <summary>
    /// Hides the panel and empties it.
    /// </summary>
    private void Reset()
    {
        IsOpen = false;
        ResultMessageId = null;
        IsRunning = false;
        IsQueued = false;
        Clear();
    }

    /// <summary>
    /// Follows the request the panel shows.
    /// </summary>
    /// <param name="sender">The request.</param>
    /// <param name="e">The event arguments.</param>
    private void OnJobChanged(object? sender, EventArgs e)
    {
        if (sender is AiJob job && ReferenceEquals(job, _job))
        {
            Mirror(job);
        }
    }

    /// <summary>
    /// Copies what a request has so far into the panel.
    /// </summary>
    /// <param name="job">The request.</param>
    private void Mirror(AiJob job)
    {
        if (job.State == AiJobState.Removed)
        {
            // The message was deleted: there is nothing left to summarize or translate, so the panel goes away.
            Close();
            return;
        }

        if (job.State == AiJobState.Stopped && !job.Notices.Contains(AiNotice.Stopped))
        {
            // Ended without the user stopping it here: another panel closed or replaced it, or its service was taken away.
            Detach();
            Reset();
            return;
        }

        IsQueued = job.State == AiJobState.Queued;
        IsRunning = job.IsLive;
        ProgressTotal = job.ProgressTotal;
        ProgressDone = job.ProgressDone;

        // The HTML first, so the text of a translation with a layout is never shown in its place.
        ResultHtml = job.Html;
        Text = job.Text;
        lock (_noticeGate)
        {
            _notices.Clear();
            _notices.AddRange(job.Notices);
            _untranslated = job.Untranslated;
        }

        OnPropertyChanged(nameof(NoticeText));
        SetError(job.Error);
    }

    /// <summary>
    /// Gets a value indicating whether a task has a service.
    /// </summary>
    /// <param name="task">The task.</param>
    /// <returns><see langword="true"/> when its feature is available.</returns>
    private bool IsAvailable(AiMessageTask task)
    {
        return task == AiMessageTask.Summarize ? CanSummarize : CanTranslate;
    }

    /// <summary>
    /// Empties the panel.
    /// </summary>
    private void Clear()
    {
        Text = string.Empty;
        ResultHtml = null;
        ShowOriginal = false;
        ProgressDone = 0;
        ProgressTotal = 0;
        lock (_noticeGate)
        {
            _untranslated = 0;
            _notices.Clear();
        }

        OnPropertyChanged(nameof(NoticeText));
        SetError(null);
    }

    /// <summary>
    /// Shows or clears the problem.
    /// </summary>
    /// <param name="error">Builds the text in the current language, or <see langword="null"/>.</param>
    private void SetError(Func<string>? error)
    {
        _error = error;
        OnPropertyChanged(nameof(ErrorText));
    }

    /// <summary>
    /// Reads which actions have a service.
    /// </summary>
    private void ReadAvailability()
    {
        var ai = _settings.Ai;
        CanSummarize = ai.IsAvailable(AiFeature.Summary);
        CanTranslate = ai.IsAvailable(AiFeature.Translation);
        CanClassify = ai.IsAvailable(AiFeature.Classification);
    }

    /// <summary>
    /// Offers or withdraws the actions after the settings changed.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        // The event may come from any thread, and a failure of this update would only be a bug worth surfacing there.
        _ = _uiThread.InvokeAsync(() =>
        {
            var couldTranslate = CanTranslate;
            ReadAvailability();
            if (IsOpen && !IsAvailable(_task))
            {
                Close();
            }

            // The shown message was not looked up while translating had no service.
            if (!couldTranslate && CanTranslate && !IsOpen && _message is { } message)
            {
                Lookup = ShowKeptTranslationAsync(message);
            }

            return Task.CompletedTask;
        });
    }
}
