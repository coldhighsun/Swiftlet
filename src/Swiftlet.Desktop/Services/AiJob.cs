using System.Text;
using Mediator;
using Microsoft.Extensions.Logging;
using Swiftlet.Application.Ai;
using Swiftlet.Application.Messages;
using Swiftlet.Desktop.Formatting;
using Swiftlet.Desktop.Localization;

namespace Swiftlet.Desktop.Services;

/// <summary>
/// Where a job is in its life.
/// </summary>
public enum AiJobState
{
    /// <summary>
    /// Waiting for a free place, because other jobs are running.
    /// </summary>
    Queued,

    /// <summary>
    /// Asking the service.
    /// </summary>
    Running,

    /// <summary>
    /// Finished and answered.
    /// </summary>
    Completed,

    /// <summary>
    /// Ended with a problem.
    /// </summary>
    Failed,

    /// <summary>
    /// Stopped before it ended by itself.
    /// </summary>
    Stopped,

    /// <summary>
    /// Ended because its message was deleted.
    /// </summary>
    Removed,
}

/// <summary>
/// What can be remarked about an answer.
/// </summary>
public enum AiNotice
{
    /// <summary>
    /// Only the beginning of the message was sent.
    /// </summary>
    InputTruncated,

    /// <summary>
    /// The answer stopped at the length limit.
    /// </summary>
    OutputTruncated,

    /// <summary>
    /// The user stopped the request.
    /// </summary>
    Stopped,
}

/// <summary>
/// One summary or translation of one message. It asks the service by itself and collects the answer as it arrives, so it
/// goes on when no panel shows it, and a panel that shows it later finds what has arrived so far. Created and started by
/// <see cref="AiJobRegistry"/>.
/// </summary>
public sealed class AiJob : IDisposable
{
    /// <summary>
    /// Guards the state, the answer and <see cref="_cancellation"/>.
    /// </summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// The localizer, for the problems told in the panel.
    /// </summary>
    private readonly ILocalizer _localizer;

    /// <summary>
    /// The answer received so far.
    /// </summary>
    private readonly StringBuilder _text = new();

    /// <summary>
    /// The remarks about the answer.
    /// </summary>
    private readonly List<AiNotice> _notices = [];

    /// <summary>
    /// Completes when the job ended, however it ended.
    /// </summary>
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Cancels the request.
    /// </summary>
    private readonly CancellationTokenSource _cancellation = new();

    /// <summary>
    /// The status line entry while the job runs.
    /// </summary>
    private AiActivityTracker.Activity? _activity;

    /// <summary>
    /// Initializes a new instance of the <see cref="AiJob"/> class, waiting to be started.
    /// </summary>
    /// <param name="accountId">The account that owns the message.</param>
    /// <param name="messageId">The message.</param>
    /// <param name="task">What to do with it.</param>
    /// <param name="language">The language of the answer.</param>
    /// <param name="fresh">Whether to ask again although an answer is kept.</param>
    /// <param name="localizer">The localizer.</param>
    internal AiJob(Guid accountId, Guid messageId, AiMessageTask task, AiLanguage language, bool fresh, ILocalizer localizer)
    {
        AccountId = accountId;
        MessageId = messageId;
        Operation = task;
        Language = language;
        Fresh = fresh;
        _localizer = localizer;
    }

    /// <summary>
    /// Raised when the state or the answer changed, on the thread that changed it.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Gets the account that owns the message.
    /// </summary>
    public Guid AccountId { get; }

    /// <summary>
    /// Gets the message.
    /// </summary>
    public Guid MessageId { get; }

    /// <summary>
    /// Gets what the job does with the message.
    /// </summary>
    public AiMessageTask Operation { get; }

    /// <summary>
    /// Gets the language of the answer.
    /// </summary>
    public AiLanguage Language { get; }

    /// <summary>
    /// Gets a value indicating whether the job ignores an answer that is kept.
    /// </summary>
    public bool Fresh { get; }

    /// <summary>
    /// Gets where the job is in its life.
    /// </summary>
    public AiJobState State { get; private set; } = AiJobState.Queued;

    /// <summary>
    /// Gets a value indicating whether the job is waiting or running.
    /// </summary>
    public bool IsLive => State is AiJobState.Queued or AiJobState.Running;

    /// <summary>
    /// Gets the answer received so far.
    /// </summary>
    public string Text
    {
        get
        {
            lock (_gate)
            {
                return _text.ToString();
            }
        }
    }

    /// <summary>
    /// Gets the translated message as HTML, or <see langword="null"/> for a plain answer.
    /// </summary>
    public string? Html { get; private set; }

    /// <summary>
    /// Gets how many pieces of an HTML translation are done.
    /// </summary>
    public int ProgressDone { get; private set; }

    /// <summary>
    /// Gets how many pieces an HTML translation has.
    /// </summary>
    public int ProgressTotal { get; private set; }

    /// <summary>
    /// Gets how many pieces of an HTML translation stayed in their language.
    /// </summary>
    public int Untranslated { get; private set; }

    /// <summary>
    /// Gets the remarks about the answer.
    /// </summary>
    public IReadOnlyList<AiNotice> Notices
    {
        get
        {
            lock (_gate)
            {
                return [.. _notices];
            }
        }
    }

    /// <summary>
    /// Gets the problem, as text in the current language, or <see langword="null"/>.
    /// </summary>
    public Func<string>? Error { get; private set; }

    /// <summary>
    /// Gets a task that completes when the job ended, however it ended.
    /// </summary>
    public Task Completion => _completion.Task;

    /// <summary>
    /// Releases the cancellation source. The job does this by itself when it ended, so calling it is only needed for a
    /// job that never ran; never call it on a running job.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _cancellation.Dispose();
        }
    }

    /// <summary>
    /// Stops the job: a running request is cancelled, a waiting one never starts. What arrived stays.
    /// </summary>
    /// <param name="withNotice">Whether the answer is marked as stopped, which is what a stop by the user does.</param>
    /// <returns><see langword="true"/> when the job was waiting, so nothing is left to end it.</returns>
    internal bool Stop(bool withNotice)
    {
        bool wasQueued;
        lock (_gate)
        {
            if (!IsLive)
            {
                return false;
            }

            wasQueued = State == AiJobState.Queued;
            State = AiJobState.Stopped;
            if (withNotice)
            {
                _notices.Add(AiNotice.Stopped);
            }

            _cancellation.Cancel();
            _activity?.Dispose();
            _activity = null;
        }

        if (wasQueued)
        {
            Dispose();
            _completion.TrySetResult();
        }

        OnChanged();
        return wasQueued;
    }

    /// <summary>
    /// Marks the job as running; the registry calls it when a place is free, before <see cref="RunAsync"/>.
    /// </summary>
    /// <returns><see langword="false"/> when the job was stopped in the meantime and must not run.</returns>
    internal bool TryBegin()
    {
        lock (_gate)
        {
            if (State != AiJobState.Queued)
            {
                return false;
            }

            State = AiJobState.Running;
            return true;
        }
    }

    /// <summary>
    /// Asks the service and collects the answer as it arrives, until it ended or was stopped.
    /// </summary>
    /// <param name="dispatcher">The request dispatcher.</param>
    /// <param name="tracker">Shows the job in the status line; optional.</param>
    /// <param name="logger">The logger; optional.</param>
    /// <returns>A task that completes when the job ended.</returns>
    internal async Task RunAsync(IRequestDispatcher dispatcher, AiActivityTracker? tracker, ILogger? logger)
    {
        var token = _cancellation.Token;
        lock (_gate)
        {
            if (State == AiJobState.Running)
            {
                _activity = tracker?.Begin(Operation == AiMessageTask.Summarize ? AiActivityKind.Summary : AiActivityKind.Translation);
            }
        }

        OnChanged();
        IStreamQuery<AiOutput> query = Operation == AiMessageTask.Summarize
            ? new SummarizeMessageQuery(AccountId, MessageId, Language, Fresh)
            : new TranslateMessageQuery(AccountId, MessageId, Language, Fresh);
        var refused = false;
        var end = AiJobState.Completed;
        try
        {
            await foreach (var part in dispatcher.StreamAsync(query, token))
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }

                refused |= Receive(part);
            }

            if (!token.IsCancellationRequested && !refused && string.IsNullOrWhiteSpace(Text))
            {
                Fail(() => _localizer["Ai_EmptyAnswer"]);
            }
        }
        catch (MessageRemovedException)
        {
            // The message was deleted: there is nothing left to summarize or translate.
            end = AiJobState.Removed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Stopped by the user or because the service was taken away; what arrived stays as it is.
        }
        catch (AiException ex)
        {
            Fail(() => AiFailureText.Describe(_localizer, ex));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // This is the UI boundary: reading the message or the stored key can fail too.
            logger?.LogWarning(ex, "The AI request could not be completed");
            var message = ex.Message;
            Fail(() => _localizer.Format("Error_Format", _localizer["Ai_ErrorUnknown"], message));
        }
        finally
        {
            Finish(end);
        }
    }

    /// <summary>
    /// Takes one part of the answer.
    /// </summary>
    /// <param name="part">The part.</param>
    /// <returns><see langword="true"/> when the service declined to answer.</returns>
    private bool Receive(AiOutput part)
    {
        var refused = false;
        lock (_gate)
        {
            switch (part.Kind)
            {
                case AiOutputKind.Text:
                    _text.Append(part.Text);
                    break;
                case AiOutputKind.InputTruncated:
                    _notices.Add(AiNotice.InputTruncated);
                    break;
                case AiOutputKind.OutputTruncated:
                    _notices.Add(AiNotice.OutputTruncated);
                    break;
                case AiOutputKind.Html:
                    Html = part.Text;
                    break;
                case AiOutputKind.Progress:
                    ProgressTotal = part.Total;
                    ProgressDone = part.Done;
                    _activity?.Report(part.Done, part.Total);
                    break;
                case AiOutputKind.PartlyTranslated:
                    Untranslated = part.Done;
                    break;
                case AiOutputKind.Refused:
                    refused = true;
                    _text.Clear();
                    Html = null;
                    Error = () => _localizer["Ai_Refused"];
                    break;
            }
        }

        OnChanged();
        return refused;
    }

    /// <summary>
    /// Records a problem, unless the job was stopped, in which case nobody wants to hear about it.
    /// </summary>
    /// <param name="error">Builds the text in the current language.</param>
    private void Fail(Func<string> error)
    {
        lock (_gate)
        {
            if (State == AiJobState.Running)
            {
                Error = error;
            }
        }
    }

    /// <summary>
    /// Ends the job: the state it had when the request ended, unless it was stopped, and everything it held is released.
    /// </summary>
    /// <param name="state">The state to end in; <see cref="AiJobState.Completed"/> becomes <see cref="AiJobState.Failed"/> when there is a problem.</param>
    private void Finish(AiJobState state)
    {
        lock (_gate)
        {
            if (State == AiJobState.Running)
            {
                State = state == AiJobState.Completed && Error is not null ? AiJobState.Failed : state;
            }

            _activity?.Dispose();
            _activity = null;
            _cancellation.Dispose();
        }

        OnChanged();
        _completion.TrySetResult();
    }

    /// <summary>
    /// Raises <see cref="Changed"/>.
    /// </summary>
    private void OnChanged()
    {
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
