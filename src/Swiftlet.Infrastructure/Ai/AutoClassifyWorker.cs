using System.Threading.Channels;
using Mediator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Swiftlet.Application.Ai;
using Swiftlet.Application.Sync;
using ThrottledLogging;

namespace Swiftlet.Infrastructure.Ai;

/// <summary>
/// Background service that classifies new mail as it arrives and applies the labels the AI service
/// suggests, when the user switched the automatic classification on. The sync only queues the messages: it must never
/// wait for the AI service.
/// </summary>
/// <param name="scopeFactory">The service scope factory.</param>
/// <param name="events">Reports new mail and is told which accounts changed.</param>
/// <param name="settings">The AI settings, read before every batch because the user can switch the feature off at any time.</param>
/// <param name="language">The language of the interface, which new label names are written in.</param>
/// <param name="timeProvider">The clock.</param>
/// <param name="logger">The logger.</param>
public sealed class AutoClassifyWorker(
    IServiceScopeFactory scopeFactory,
    SyncEvents events,
    IAiSettings settings,
    IUiLanguage language,
    TimeProvider timeProvider,
    ILogger<AutoClassifyWorker> logger) : BackgroundService
{
    /// <summary>
    /// How many messages wait at most; further ones are dropped, so a long absence cannot cause hundreds of requests.
    /// </summary>
    internal const int QueueCapacity = 200;

    /// <summary>
    /// How many handled message identifiers are remembered, to ignore a message announced twice.
    /// </summary>
    private const int RememberedMessages = 1_000;

    /// <summary>
    /// How long a message waits for others that arrive with it, so they are asked about together.
    /// </summary>
    internal static readonly TimeSpan GatherDelay = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long automatic classification stops after a failure that concerns every message, such as a rejected key, so a
    /// service that does not work is not tried for each new message.
    /// </summary>
    internal static readonly TimeSpan PauseAfterFailure = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How many new labels the automatic classification may create within <see cref="LabelBudgetWindow"/>. Mail is
    /// written by other people, so what it makes the model propose must not be able to fill the label tree.
    /// </summary>
    internal const int MaxNewLabelsPerWindow = 10;

    /// <summary>
    /// The period the label budget covers.
    /// </summary>
    internal static readonly TimeSpan LabelBudgetWindow = TimeSpan.FromHours(1);

    /// <summary>
    /// The shortest time between two warnings about a full queue.
    /// </summary>
    internal static readonly TimeSpan OverflowLogInterval = TimeSpan.FromMinutes(1);

    /// <summary>
    /// The key under which the warnings about a full queue are throttled.
    /// </summary>
    internal const string OverflowLogKey = "auto-classify-queue-full";

    /// <summary>
    /// The messages waiting to be classified.
    /// </summary>
    private readonly Channel<MessageReference> _queue = Channel.CreateBounded<MessageReference>(
        new BoundedChannelOptions(QueueCapacity)
        {
            // Not DropWrite: that drops silently and still reports success, so a full queue could not be noticed.
            // Nobody waits to write; the writers only call TryWrite, which returns false while the queue is full.
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
        });

    /// <summary>
    /// The identifiers handled lately, as a set for lookup.
    /// </summary>
    private readonly HashSet<Guid> _handled = [];

    /// <summary>
    /// The identifiers handled lately, oldest first.
    /// </summary>
    private readonly Queue<Guid> _handledOrder = new();

    /// <summary>
    /// The time until which nothing is classified, after a failure.
    /// </summary>
    private DateTimeOffset _pausedUntil = DateTimeOffset.MinValue;

    /// <summary>
    /// The labels created lately, with when, to keep within <see cref="MaxNewLabelsPerWindow"/>.
    /// </summary>
    private readonly Queue<(DateTimeOffset At, int Count)> _created = new();

    /// <summary>
    /// Queues the messages of an announcement. It does nothing when the automatic classification is off.
    /// </summary>
    /// <param name="sender">The event source.</param>
    /// <param name="e">The event data.</param>
    internal void OnNewMailArrived(object? sender, NewMailEventArgs e)
    {
        if (!settings.Ai.IsAutoClassifyActive)
        {
            return;
        }

        foreach (var message in e.Messages)
        {
            if (!_queue.Writer.TryWrite(new MessageReference(e.AccountId, message.MessageId)))
            {
                // After a long absence thousands of messages can arrive: one line per interval, which says how many were
                // left out.
                logger.LogWarningThrottled(
                    OverflowLogKey,
                    OverflowLogInterval,
                    "Automatic classification is behind; new messages are not classified");
            }
        }
    }

    /// <summary>
    /// Classifies one batch and applies the result. Failures are logged and never thrown, so the worker keeps running.
    /// </summary>
    /// <param name="batch">The messages, at most <see cref="ClassifyMessagesQuery.MaxMessages"/>.</param>
    /// <param name="cancellationToken">The shutdown token.</param>
    /// <returns>A task that completes when the batch is done.</returns>
    internal async Task ProcessAsync(IReadOnlyList<MessageReference> batch, CancellationToken cancellationToken)
    {
        if (timeProvider.GetUtcNow() < _pausedUntil || !settings.Ai.IsAutoClassifyActive)
        {
            return;
        }

        // A message is remembered only once it was answered, so one that failed is asked about again when announced again.
        var fresh = batch.Where(reference => !_handled.Contains(reference.MessageId)).DistinctBy(r => r.MessageId).ToList();
        if (fresh.Count == 0)
        {
            return;
        }

        events.RaiseAutoClassifyProgressed(fresh.Count, finished: false);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            var query = new ClassifyMessagesQuery(
                fresh, AiLanguages.FromCultureName(language.CultureName), IsAutomatic: true);
            var results = new List<MessageClassification>();
            try
            {
                await foreach (var result in sender.CreateStream(query, cancellationToken))
                {
                    results.Add(result);
                }
            }
            catch (AiException ex)
            {
                // Concerns every message: what was answered before is still applied, then the service is left alone.
                if (ex.Failure == AiFailure.NotConfigured)
                {
                    // The settings changed during the batch: nothing is wrong with a service, so there is no pause.
                    logger.LogInformation("Automatic classification stopped because the AI settings changed");
                }
                else
                {
                    _pausedUntil = timeProvider.GetUtcNow() + PauseAfterFailure;
                    logger.LogWarning("Automatic classification stopped for a while: {Failure}", ex.Failure);
                }

                // The messages without an answer wait instead of being lost; they are dropped if it is off by then.
                var answeredByNow = results.Select(r => r.Message).ToHashSet();
                foreach (var unanswered in fresh.Where(f => !answeredByNow.Contains(f)))
                {
                    _queue.Writer.TryWrite(unanswered);
                }
            }

            // A message that failed for itself is not remembered, so announcing it again asks again.
            var answered = results.Where(r => r.Status != ClassificationStatus.Failed).Select(r => r.Message.MessageId).ToList();

            // Read again: the user may have switched it off while the service was answering.
            var changes = results
                .Where(r => r.Status == ClassificationStatus.Suggested)
                .Select(r => new ClassificationChange(
                    r.Message.AccountId, r.Message.MessageId, r.LabelIds, r.NewLabelNames))
                .ToList();
            var current = settings.Ai;
            if (!current.IsAutoClassifyActive)
            {
                return;
            }

            if (changes.Count == 0)
            {
                Remember(answered);
                return;
            }

            var now = timeProvider.GetUtcNow();
            var applied = await sender.Send(
                new ApplyClassificationCommand(changes, current.AutoCreateLabels, LabelBudget(now)), cancellationToken);
            Remember(answered);
            if (applied.LabelsCreated > 0)
            {
                _created.Enqueue((now, applied.LabelsCreated));
            }

            logger.LogInformation(
                "Automatic classification: {Asked} asked, {Changed} changed, {Created} labels created, {Skipped} skipped",
                fresh.Count,
                applied.MessagesChanged,
                applied.LabelsCreated,
                applied.MessagesSkipped);

            // The list and the label tree follow the sync events of an account.
            foreach (var accountId in applied.AccountIds)
            {
                events.RaiseAccountSynced(accountId, 0);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Mail is classified again only when it is announced again; the next batch is not affected.
            logger.LogWarning(ex, "Automatic classification of {Count} messages failed", fresh.Count);
        }
        finally
        {
            events.RaiseAutoClassifyProgressed(fresh.Count, finished: true);
        }
    }

    /// <summary>
    /// Starts listening before the loop starts, so no announcement is missed while the loop is being scheduled.
    /// </summary>
    /// <param name="cancellationToken">The start token.</param>
    /// <returns>A task that completes when the loop has been started.</returns>
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        events.NewMailArrived += OnNewMailArrived;
        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        events.NewMailArrived -= OnNewMailArrived;
        base.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                // During a pause the messages stay in the queue, which holds back new ones only when it is full.
                var pause = _pausedUntil - timeProvider.GetUtcNow();
                if (pause > TimeSpan.Zero)
                {
                    await Task.Delay(pause, timeProvider, stoppingToken);
                }

                var batch = new List<MessageReference> { await _queue.Reader.ReadAsync(stoppingToken) };
                await Task.Delay(GatherDelay, timeProvider, stoppingToken);
                while (batch.Count < ClassifyMessagesQuery.MaxMessages && _queue.Reader.TryRead(out var next))
                {
                    batch.Add(next);
                }

                await ProcessAsync(batch, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down; messages not classified yet stay as they are.
        }
        finally
        {
            events.NewMailArrived -= OnNewMailArrived;
        }
    }

    /// <summary>
    /// Gets how many new labels may still be created: the budget minus what was created within the window.
    /// </summary>
    /// <param name="now">The current time.</param>
    /// <returns>The number of labels; zero when the budget is used up.</returns>
    private int LabelBudget(DateTimeOffset now)
    {
        while (_created.Count > 0 && _created.Peek().At <= now - LabelBudgetWindow)
        {
            _created.Dequeue();
        }

        return Math.Max(0, MaxNewLabelsPerWindow - _created.Sum(entry => entry.Count));
    }

    /// <summary>
    /// Notes messages as handled, so announcing them again does not ask again.
    /// </summary>
    /// <param name="messageIds">The message identifiers.</param>
    private void Remember(IEnumerable<Guid> messageIds)
    {
        foreach (var messageId in messageIds)
        {
            if (_handled.Add(messageId))
            {
                _handledOrder.Enqueue(messageId);
            }
        }

        while (_handledOrder.Count > RememberedMessages)
        {
            _handled.Remove(_handledOrder.Dequeue());
        }
    }
}
