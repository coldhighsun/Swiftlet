using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mediator;
using Microsoft.Extensions.Logging;
using Swiftlet.Application.Ai;
using Swiftlet.Application.Labels;
using Swiftlet.Application.Messages;
using Swiftlet.Desktop.Formatting;
using Swiftlet.Desktop.Localization;
using Swiftlet.Desktop.Services;
using Swiftlet.Domain.Labels;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Desktop.ViewModels.Ai;

/// <summary>
/// One suggested change of one message.
/// </summary>
public sealed partial class SuggestionViewModel : ObservableObject
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SuggestionViewModel"/> class, ticked.
    /// </summary>
    /// <param name="text">The text shown.</param>
    /// <param name="labelId">The label to attach, if this suggests one.</param>
    /// <param name="newLabelName">The name of a label to create and attach, if this suggests one.</param>
    public SuggestionViewModel(string text, Guid? labelId, string? newLabelName = null)
    {
        Text = text;
        LabelId = labelId;
        NewLabelName = newLabelName;
        IsChecked = true;
    }

    /// <summary>
    /// Gets the name of a label that does not exist yet and is created when this is applied, if this suggests one.
    /// </summary>
    public string? NewLabelName { get; }

    /// <summary>
    /// Gets the text shown.
    /// </summary>
    public string Text { get; }

    /// <summary>
    /// Gets the label to attach, if this suggests one.
    /// </summary>
    public Guid? LabelId { get; }

    /// <summary>
    /// Gets or sets a value indicating whether the change is to be applied.
    /// </summary>
    [ObservableProperty]
    public partial bool IsChecked { get; set; }
}

/// <summary>
/// One message of the classification dialog.
/// </summary>
/// <param name="message">The message.</param>
public sealed partial class ClassifyItemViewModel(MailMessage message) : ObservableObject
{
    /// <summary>
    /// Gets the message identifiers.
    /// </summary>
    public MessageReference Reference { get; } = new(message.AccountId, message.Id);

    /// <summary>
    /// Gets the subject.
    /// </summary>
    public string Subject { get; } = message.Subject;

    /// <summary>
    /// Gets the sender.
    /// </summary>
    public string Sender { get; } = string.IsNullOrWhiteSpace(message.FromName) ? message.FromAddress : message.FromName;

    /// <summary>
    /// Gets or sets the state of a message without suggestions, or <see langword="null"/> once it has some.
    /// </summary>
    [ObservableProperty]
    public partial string? StatusText { get; set; }

    /// <summary>
    /// Gets or sets the suggestions.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<SuggestionViewModel> Suggestions { get; set; } = [];
}

/// <summary>
/// The view model of the dialog that suggests labels and applies the ticked ones.
/// </summary>
public sealed partial class ClassifyViewModel : ObservableObject, IDisposable
{
    /// <summary>
    /// The request dispatcher.
    /// </summary>
    private readonly IRequestDispatcher _dispatcher;

    /// <summary>
    /// The localizer.
    /// </summary>
    private readonly ILocalizer _localizer;

    /// <summary>
    /// The existing labels.
    /// </summary>
    private readonly IReadOnlyList<Label> _labels;

    /// <summary>
    /// The labels created by applying, by name, so a name suggested for several messages is created once and a retry
    /// after a failure does not create it again.
    /// </summary>
    private readonly Dictionary<string, Guid> _createdLabels = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The logger, if any.
    /// </summary>
    private readonly ILogger? _logger;

    /// <summary>
    /// Cancels the running request.
    /// </summary>
    private readonly CancellationTokenSource _cancellation = new();

    /// <summary>
    /// Tells the status line what is running, if anything is listening.
    /// </summary>
    private readonly AiActivityTracker? _tracker;

    /// <summary>
    /// The status line entry of the running request.
    /// </summary>
    private AiActivityTracker.Activity? _activity;

    /// <summary>
    /// How many messages have a result.
    /// </summary>
    private int _done;

    /// <summary>
    /// The reasons of failed requests already shown on a message, so a failure shared by all is not repeated on each.
    /// </summary>
    private readonly HashSet<(int? Status, string Detail)> _shownReasons = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="ClassifyViewModel"/> class.
    /// </summary>
    /// <param name="dispatcher">The request dispatcher.</param>
    /// <param name="localizer">The localizer.</param>
    /// <param name="messages">The selected messages.</param>
    /// <param name="labels">The existing labels.</param>
    /// <param name="logger">The logger; optional.</param>
    /// <param name="tracker">Shows the running request in the status line; optional.</param>
    public ClassifyViewModel(
        IRequestDispatcher dispatcher,
        ILocalizer localizer,
        IReadOnlyList<MailMessage> messages,
        IReadOnlyList<Label> labels,
        ILogger<ClassifyViewModel>? logger = null,
        AiActivityTracker? tracker = null)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(messages);
        _dispatcher = dispatcher;
        _localizer = localizer;
        _labels = labels;
        _logger = logger;
        _tracker = tracker;
        Items = [.. messages.Take(ClassifyMessagesQuery.MaxMessages)
            .Select(m => new ClassifyItemViewModel(m) { StatusText = localizer["Classify_Waiting"] })];
        LimitText = messages.Count > Items.Count
            ? localizer.Format("Classify_Limit", ClassifyMessagesQuery.MaxMessages)
            : null;
        UpdateProgress();
    }

    /// <summary>
    /// Raised when the window should close.
    /// </summary>
    public event EventHandler? CloseRequested;

    /// <summary>
    /// Gets the messages.
    /// </summary>
    public IReadOnlyList<ClassifyItemViewModel> Items { get; }

    /// <summary>
    /// Gets the note that not all selected messages are classified, or <see langword="null"/>.
    /// </summary>
    public string? LimitText { get; }

    /// <summary>
    /// Gets a value indicating whether something was changed.
    /// </summary>
    public bool HasChanges { get; private set; }

    /// <summary>
    /// Gets or sets how many messages are done.
    /// </summary>
    [ObservableProperty]
    public partial string ProgressText { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether results are still arriving.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StopCommand), nameof(ApplyCommand))]
    public partial bool IsRunning { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the changes are being saved.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    public partial bool IsApplying { get; set; }

    /// <summary>
    /// Gets or sets the problem, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? ErrorText { get; set; }

    /// <summary>
    /// Gets the running request, so tests can wait for it.
    /// </summary>
    internal Task Running { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Starts classifying; called once the window is shown.
    /// </summary>
    public void Start()
    {
        IsRunning = true;
        Running = ReceiveAsync();
    }

    /// <summary>
    /// Cancels the request; called when the window has closed.
    /// </summary>
    public void Dispose()
    {
        _cancellation.Cancel();
        _cancellation.Dispose();
    }

    /// <summary>
    /// Stops asking and keeps the suggestions received.
    /// </summary>
    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Stop()
    {
        _cancellation.Cancel();
    }

    /// <summary>
    /// Saves the ticked suggestions and closes the window.
    /// </summary>
    /// <returns>A task that completes when the changes are saved or the failure is shown.</returns>
    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        ErrorText = null;
        IsApplying = true;
        try
        {
            foreach (var item in Items)
            {
                var (accountId, messageId) = item.Reference;
                foreach (var suggestion in item.Suggestions.Where(s => s.IsChecked))
                {
                    if (suggestion.NewLabelName is { } newName)
                    {
                        var created = await EnsureLabelAsync(newName);
                        await _dispatcher.SendAsync(new SetMessageLabelCommand(accountId, messageId, created, true));
                    }
                    else if (suggestion.LabelId is { } labelId)
                    {
                        await _dispatcher.SendAsync(new SetMessageLabelCommand(accountId, messageId, labelId, true));
                    }

                    HasChanges = true;
                }
            }

            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // This is the UI boundary: what was applied stays, and the user can try the rest again.
            _logger?.LogWarning(ex, "The classification could not be applied");
            ErrorText = _localizer.Format("Classify_ApplyFailed", ex.Message);
        }
        finally
        {
            IsApplying = false;
        }
    }

    /// <summary>
    /// Gets the identifier of the label with a name, creating the label the first time the name is needed.
    /// </summary>
    /// <param name="name">The label name.</param>
    /// <returns>The label identifier.</returns>
    private async Task<Guid> EnsureLabelAsync(string name)
    {
        if (_createdLabels.TryGetValue(name, out var known))
        {
            return known;
        }

        // A preset status label keeps its own color; the others take the palette in turn, so neighbours differ.
        var color = StatusLabel.ColorOf(name) ?? LabelPalette.ColorAt(_labels.Count + _createdLabels.Count);
        var id = await _dispatcher.SendAsync(new CreateLabelCommand(name, color));
        _createdLabels[name] = id;

        // The tree must show the label even when nothing else is applied.
        HasChanges = true;
        return id;
    }

    /// <summary>
    /// Closes the window without applying anything more.
    /// </summary>
    [RelayCommand]
    private void Close()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Gets a value indicating whether the suggestions can be applied. Which ones are ticked is not tracked: applying
    /// none just closes the window.
    /// </summary>
    private bool CanApply => !IsRunning && !IsApplying && Items.Any(i => i.Suggestions.Count > 0);

    /// <summary>
    /// Shows the results as they arrive.
    /// </summary>
    /// <returns>A task that completes when the request ended.</returns>
    private async Task ReceiveAsync()
    {
        var token = _cancellation.Token;
        using var activity = _tracker?.Begin(AiActivityKind.Classification, Items.Count);
        _activity = activity;
        try
        {
            var query = new ClassifyMessagesQuery(
                [.. Items.Select(i => i.Reference)], AiLanguages.FromCultureName(_localizer.Language));
            await foreach (var result in _dispatcher.StreamAsync(query, token))
            {
                if (token.IsCancellationRequested)
                {
                    break;
                }

                Show(result);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The user stopped it or closed the window.
        }
        catch (AiException ex)
        {
            ErrorText = AiFailureText.Describe(_localizer, ex);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // This is the UI boundary: reading the messages or the stored key can fail too.
            _logger?.LogWarning(ex, "The classification could not be completed");
            ErrorText = _localizer.Format("Error_Format", _localizer["Ai_ErrorUnknown"], ex.Message);
        }
        finally
        {
            var waiting = _localizer["Classify_Waiting"];
            foreach (var item in Items.Where(i => i.StatusText == waiting))
            {
                item.StatusText = _localizer["Classify_NotAsked"];
            }

            IsRunning = false;
        }
    }

    /// <summary>
    /// Shows the result of one message.
    /// </summary>
    /// <param name="result">The result.</param>
    private void Show(MessageClassification result)
    {
        if (Items.FirstOrDefault(i => i.Reference == result.Message) is not { } item)
        {
            return;
        }

        List<SuggestionViewModel> suggestions = [];
        foreach (var labelId in result.LabelIds)
        {
            if (_labels.FirstOrDefault(l => l.Id == labelId) is { } label)
            {
                suggestions.Add(new SuggestionViewModel(_localizer.Format("Classify_Label", label.Name), labelId));
            }
        }

        foreach (var newName in result.NewLabelNames)
        {
            suggestions.Add(new SuggestionViewModel(_localizer.Format("Classify_NewLabel", newName), null, newName));
        }

        item.Suggestions = suggestions;
        if (result.Failure is { } failure)
        {
            var detail = result.FailureDetail is { } reason && _shownReasons.Add((result.FailureStatus, reason))
                ? reason
                : null;
            item.StatusText = AiFailureText.Describe(_localizer, failure, result.FailureStatus, detail);
        }
        else if (result.Status == ClassificationStatus.Removed)
        {
            item.StatusText = _localizer["Classify_MessageGone"];
        }
        else
        {
            item.StatusText = suggestions.Count == 0 ? _localizer["Classify_NoSuggestion"] : null;
        }

        _done++;
        _activity?.Report(_done, Items.Count);
        UpdateProgress();
    }

    /// <summary>
    /// Describes how far the request got.
    /// </summary>
    private void UpdateProgress()
    {
        ProgressText = _localizer.Format("Classify_Progress", _done, Items.Count);
    }
}
