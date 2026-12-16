using Microsoft.Extensions.Logging;
using Swiftlet.Application.Ai;
using Swiftlet.Desktop.Localization;

namespace Swiftlet.Desktop.Services;

/// <summary>
/// Runs the summaries and translations the user asked for, apart from the panel that shows them: switching to another
/// message only stops showing a job, it does not cancel it, and a panel that shows the message again finds the job, or
/// what it left. At most <see cref="MaxRunning"/> jobs ask a service at a time; the others wait in the order they were
/// started. A message has at most one job: starting another one for it replaces the first. Create it and use it on the UI
/// thread, where the answers are collected as well.
/// </summary>
public sealed class AiJobRegistry : IDisposable
{
    /// <summary>
    /// How many jobs ask a service at the same time. A translation of a long message is many requests, so more would
    /// soon meet the limits of the service.
    /// </summary>
    public const int MaxRunning = 2;

    /// <summary>
    /// How many ended jobs are kept for the user to come back to, as many as the answers kept in memory.
    /// </summary>
    public const int MaxEnded = 20;

    /// <summary>
    /// Guards the jobs and the number of running ones.
    /// </summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// The jobs, oldest first.
    /// </summary>
    private readonly List<AiJob> _jobs = [];

    /// <summary>
    /// The request dispatcher.
    /// </summary>
    private readonly IRequestDispatcher _dispatcher;

    /// <summary>
    /// The localizer, for the jobs' problem texts.
    /// </summary>
    private readonly ILocalizer _localizer;

    /// <summary>
    /// The AI settings, which decide whether a job may go on.
    /// </summary>
    private readonly IAiSettings _settings;

    /// <summary>
    /// Brings settings changes to the UI thread.
    /// </summary>
    private readonly IUiThread _uiThread;

    /// <summary>
    /// Shows the running jobs in the status line, if anything is listening.
    /// </summary>
    private readonly AiActivityTracker? _tracker;

    /// <summary>
    /// The logger, if any.
    /// </summary>
    private readonly ILogger? _logger;

    /// <summary>
    /// How many jobs are running.
    /// </summary>
    private int _running;

    /// <summary>
    /// Initializes a new instance of the <see cref="AiJobRegistry"/> class.
    /// </summary>
    /// <param name="dispatcher">The request dispatcher.</param>
    /// <param name="localizer">The localizer.</param>
    /// <param name="settings">The AI settings.</param>
    /// <param name="uiThread">The UI thread marshaller.</param>
    /// <param name="tracker">Shows running jobs in the status line; optional.</param>
    /// <param name="logger">The logger; optional.</param>
    public AiJobRegistry(
        IRequestDispatcher dispatcher,
        ILocalizer localizer,
        IAiSettings settings,
        IUiThread uiThread,
        AiActivityTracker? tracker = null,
        ILogger<AiJobRegistry>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _dispatcher = dispatcher;
        _localizer = localizer;
        _settings = settings;
        _uiThread = uiThread;
        _tracker = tracker;
        _logger = logger;
        settings.AiChanged += OnSettingsChanged;
    }

    /// <summary>
    /// Starts a job, or hands out the one that already does the same: a job that waits or runs for the same message, task
    /// and language is shared, unless a fresh answer is wanted. Any other job of the message is stopped and forgotten.
    /// </summary>
    /// <param name="accountId">The account that owns the message.</param>
    /// <param name="messageId">The message.</param>
    /// <param name="task">What to do with it.</param>
    /// <param name="language">The language of the answer.</param>
    /// <param name="fresh">Whether to ask again although an answer is kept.</param>
    /// <returns>The job; it may be waiting for a free place.</returns>
    public AiJob Start(Guid accountId, Guid messageId, AiMessageTask task, AiLanguage language, bool fresh)
    {
        AiJob? replaced;
        AiJob job;
        lock (_gate)
        {
            replaced = _jobs.Find(j => j.MessageId == messageId);
            if (replaced is { IsLive: true } && !fresh && replaced.Operation == task && replaced.Language == language)
            {
                return replaced;
            }

            if (replaced is not null)
            {
                _jobs.Remove(replaced);
            }

            job = new AiJob(accountId, messageId, task, language, fresh, _localizer);
            _jobs.Add(job);
            ForgetOldestEnded();
        }

        // Stopped outside the lock: its listeners run while it changes.
        replaced?.Stop(withNotice: false);
        Pump();
        return job;
    }

    /// <summary>
    /// Gets the job of a message: one that waits or runs, or an ended one the user has not closed yet.
    /// </summary>
    /// <param name="messageId">The message.</param>
    /// <returns>The job, or <see langword="null"/>.</returns>
    public AiJob? Find(Guid messageId)
    {
        lock (_gate)
        {
            var job = _jobs.Find(j => j.MessageId == messageId);
            if (job is { State: AiJobState.Removed })
            {
                // The message is gone, so nobody can come back to it.
                _jobs.Remove(job);
                return null;
            }

            return job;
        }
    }

    /// <summary>
    /// Stops a job, if it still waits or runs, and forgets it.
    /// </summary>
    /// <param name="job">The job.</param>
    public void Dismiss(AiJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        lock (_gate)
        {
            _jobs.Remove(job);
        }

        job.Stop(withNotice: false);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _settings.AiChanged -= OnSettingsChanged;
        AiJob[] jobs;
        lock (_gate)
        {
            jobs = [.. _jobs];
            _jobs.Clear();
        }

        foreach (var job in jobs)
        {
            job.Stop(withNotice: false);
        }
    }

    /// <summary>
    /// Starts waiting jobs while there is room for them.
    /// </summary>
    private void Pump()
    {
        while (true)
        {
            AiJob? next;
            lock (_gate)
            {
                if (_running >= MaxRunning)
                {
                    return;
                }

                next = _jobs.Find(j => j.State == AiJobState.Queued);
                if (next is null)
                {
                    return;
                }

                if (!next.TryBegin())
                {
                    continue;
                }

                _running++;
            }

            // Not awaited: the job runs by itself and frees its place when it ended.
            _ = RunAsync(next);
        }
    }

    /// <summary>
    /// Runs one job, then lets the next one start.
    /// </summary>
    /// <param name="job">The job.</param>
    /// <returns>A task that completes when the job ended.</returns>
    private async Task RunAsync(AiJob job)
    {
        try
        {
            await job.RunAsync(_dispatcher, _tracker, _logger);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Nobody awaits this task, and a failure must neither leave the place taken nor go unseen.
            _logger?.LogError(ex, "An AI job failed unexpectedly");
        }
        finally
        {
            lock (_gate)
            {
                _running--;
            }

            Pump();
        }
    }

    /// <summary>
    /// Forgets the oldest ended jobs beyond <see cref="MaxEnded"/>; call it while holding <see cref="_gate"/>.
    /// </summary>
    private void ForgetOldestEnded()
    {
        var ended = _jobs.Count(j => !j.IsLive);
        for (var i = 0; ended > MaxEnded && i < _jobs.Count;)
        {
            if (_jobs[i].IsLive)
            {
                i++;
                continue;
            }

            _jobs.RemoveAt(i);
            ended--;
        }
    }

    /// <summary>
    /// Ends the jobs of a feature that lost its service.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        // The event may come from any thread, and a failure of this update would only be a bug worth surfacing there.
        _ = _uiThread.InvokeAsync(() =>
        {
            AiJob[] jobs;
            lock (_gate)
            {
                jobs = [.. _jobs];
            }

            var ai = _settings.Ai;
            foreach (var job in jobs)
            {
                var feature = job.Operation == AiMessageTask.Summarize ? AiFeature.Summary : AiFeature.Translation;
                if (!ai.IsAvailable(feature))
                {
                    Dismiss(job);
                }
            }

            return Task.CompletedTask;
        });
    }
}
