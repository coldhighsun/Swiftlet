using System.Runtime.CompilerServices;
using System.Text;
using Mediator;
using Microsoft.Extensions.Logging;
using Swiftlet.Application.Logging;
using Swiftlet.Application.Messages;
using Swiftlet.Domain.Labels;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Application.Ai;

/// <summary>
/// A message to classify.
/// </summary>
/// <param name="AccountId">The account that owns it.</param>
/// <param name="MessageId">The message identifier.</param>
public sealed record MessageReference(Guid AccountId, Guid MessageId);

/// <summary>
/// How the classification of a message ended.
/// </summary>
public enum ClassificationStatus
{
    /// <summary>
    /// There is something new to apply.
    /// </summary>
    Suggested,

    /// <summary>
    /// Nothing would change, or the answer could not be read, or the model declined.
    /// </summary>
    NoSuggestion,

    /// <summary>
    /// The request for this message failed.
    /// </summary>
    Failed,

    /// <summary>
    /// The message was deleted, so it was not asked about or the request was cancelled.
    /// </summary>
    Removed,
}

/// <summary>
/// The result for one message. Only changes are suggested: labels it lacks and names of labels that do not exist yet.
/// </summary>
/// <param name="Message">The message.</param>
/// <param name="Status">How it ended.</param>
/// <param name="LabelIds">The suggested labels.</param>
/// <param name="Failure">Why the request failed.</param>
public sealed record MessageClassification(
    MessageReference Message,
    ClassificationStatus Status,
    IReadOnlyList<Guid> LabelIds,
    AiFailure? Failure = null)
{
    /// <summary>
    /// Gets the names of suggested labels that do not exist yet; nothing is created before the user applies them.
    /// </summary>
    public IReadOnlyList<string> NewLabelNames { get; init; } = [];

    /// <summary>
    /// Gets the HTTP status code of the failed request, if a response arrived.
    /// </summary>
    public int? FailureStatus { get; init; }

    /// <summary>
    /// Gets the reason the service gave for the failure; shown on screen, never logged.
    /// </summary>
    public string? FailureDetail { get; init; }
}

/// <summary>
/// Asks for labels for messages, one request per message, so the text of one cannot influence the result
/// of another. Nothing is changed.
/// </summary>
/// <param name="Messages">The messages; only the first <see cref="MaxMessages"/> are classified.</param>
/// <param name="Language">The language new label names are written in: the one of the interface.</param>
/// <param name="IsAutomatic">
/// Whether the automatic classification asks; it then sends nothing more once the user switched it off.
/// </param>
public sealed record ClassifyMessagesQuery(
    IReadOnlyList<MessageReference> Messages,
    AiLanguage Language = AiLanguage.English,
    bool IsAutomatic = false)
    : IStreamQuery<MessageClassification>, ILogDetails
{
    /// <summary>
    /// The largest number of messages of one request.
    /// </summary>
    public const int MaxMessages = 20;

    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        return $"{Messages.Count} messages";
    }
}

/// <summary>
/// Handles <see cref="ClassifyMessagesQuery"/>; results arrive as they are ready.
/// </summary>
/// <param name="answers">The connection to the service.</param>
/// <param name="messages">The message repository.</param>
/// <param name="labels">The label repository.</param>
/// <param name="removals">Reports messages that were deleted while a request about them runs.</param>
/// <param name="logger">The logger; optional.</param>
public sealed class ClassifyMessagesQueryHandler(
    AiAnswers answers,
    IMessageRepository messages,
    ILabelRepository labels,
    IMessageRemovals removals,
    ILogger<ClassifyMessagesQueryHandler>? logger = null)
    : IStreamQueryHandler<ClassifyMessagesQuery, MessageClassification>
{
    /// <summary>
    /// How many requests run at the same time when the user asked.
    /// </summary>
    private const int Concurrency = 2;

    /// <summary>
    /// How many requests run at the same time for the automatic classification: one after the other, because
    /// local servers often share one slot or cache between parallel requests and the answers must not depend on that.
    /// </summary>
    private const int AutomaticConcurrency = 1;

    /// <summary>
    /// The most body text sent per message; the beginning is enough to classify it.
    /// </summary>
    private const int MaxBodyCharacters = 4_000;

    /// <inheritdoc />
    public IAsyncEnumerable<MessageClassification> Handle(ClassifyMessagesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return StreamAsync(query, cancellationToken);
    }

    /// <summary>
    /// Classifies the messages.
    /// </summary>
    /// <param name="query">The request.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The results.</returns>
    private async IAsyncEnumerable<MessageClassification> StreamAsync(
        ClassifyMessagesQuery query,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var target = answers.RequireTarget(AiFeature.Classification);
        var existing = await labels.GetAllAsync(cancellationToken);

        // Read one after the other, because they share a database context; only the requests overlap.
        var loaded = new List<(MessageReference Reference, MailMessage? Message)>();
        foreach (var reference in query.Messages.Take(ClassifyMessagesQuery.MaxMessages))
        {
            loaded.Add((reference, await messages.GetAsync(reference.AccountId, reference.MessageId, cancellationToken)));
        }

        using var running = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var slots = new RequestSlots(query.IsAutomatic ? AutomaticConcurrency : Concurrency);
        var tasks = loaded
            .Select(item => ClassifyAsync(target, item.Reference, item.Message, existing, query, slots, running.Token))
            .ToList();
        try
        {
            await foreach (var finished in Task.WhenEach(tasks).WithCancellation(cancellationToken))
            {
                yield return await finished;
            }
        }
        finally
        {
            // After a failure that concerns every message, or when the caller stops, the others are not left running.
            await running.CancelAsync();
            // As a plain task: the results are not needed and the failures were already reported.
            await ((Task)Task.WhenAll(tasks)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>
    /// Classifies one message once a slot is free.
    /// </summary>
    /// <param name="target">The service.</param>
    /// <param name="reference">The message identifiers.</param>
    /// <param name="message">The message, or <see langword="null"/> when it is gone.</param>
    /// <param name="existing">The existing labels.</param>
    /// <param name="query">The request.</param>
    /// <param name="slots">Limits the requests running at once and stops them after a general failure.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The result.</returns>
    /// <exception cref="AiException">The service cannot be used at all.</exception>
    private async Task<MessageClassification> ClassifyAsync(
        AiTarget target,
        MessageReference reference,
        MailMessage? message,
        IReadOnlyList<Label> existing,
        ClassifyMessagesQuery query,
        RequestSlots slots,
        CancellationToken cancellationToken)
    {
        if (message is null)
        {
            return new MessageClassification(reference, ClassificationStatus.NoSuggestion, []);
        }

        if (message.IsDeletePending && message.PendingMoveFolderId is null)
        {
            return new MessageClassification(reference, ClassificationStatus.Removed, []);
        }

        using var watch = removals.Watch(reference.MessageId);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, watch.Token);
        var removedBy = watch.Token;
        var outer = cancellationToken;
        cancellationToken = linked.Token;
        var acquired = false;
        try
        {
            await slots.Free.WaitAsync(cancellationToken);
            acquired = true;
            // The caller may not have seen the failure yet, so cancellation alone does not stop the waiting requests.
            // Whichever of the failed tasks it sees first, it gets the same reason.
            if (slots.GeneralFailure is { } earlier)
            {
                throw new AiException(earlier.Failure, earlier.StatusCode) { Detail = earlier.Detail };
            }

            // The user may have taken the service away, or switched the automatic classification off, meanwhile.
            if (!answers.IsStillTarget(AiFeature.Classification, target)
                || (query.IsAutomatic && !answers.IsAutoClassifyActive))
            {
                throw new AiException(AiFailure.NotConfigured);
            }

            var content = AiContentBuilder.Build(
                message, Math.Min(target.Profile.MaxInputCharacters, MaxBodyCharacters));
            var instructions = AiPrompts.Classify(
                [.. existing.Select(l => l.Name)], content.Tag, query.Language, conservative: query.IsAutomatic);
            var answer = new StringBuilder();
            await foreach (var part in answers.AskAsync(target, instructions, content.Text, cancellationToken))
            {
                if (part.Kind == AiOutputKind.Refused)
                {
                    return new MessageClassification(reference, ClassificationStatus.NoSuggestion, []);
                }

                answer.Append(part.Text);
            }

            var (ids, newNames) = ClassificationParser.Parse(answer.ToString(), existing, query.Language);
            var added = ids.Where(id => message.Labels.All(l => l.Id != id)).ToList();

            // Identifiers and counts only, so a wrong label can be traced to its request without logging any mail text.
            logger?.LogDebug(
                "Classified message {MessageId}: {BodyCharacters} characters sent, {Labels} existing and {NewLabels} new labels answered",
                reference.MessageId.ToString("N")[..8],
                content.Text.Length,
                added.Count,
                newNames.Count);
            var status = added.Count > 0 || newNames.Count > 0
                ? ClassificationStatus.Suggested
                : ClassificationStatus.NoSuggestion;
            return new MessageClassification(reference, status, added) { NewLabelNames = newNames };
        }
        catch (OperationCanceledException) when (removedBy.IsCancellationRequested && !outer.IsCancellationRequested)
        {
            // Only this message was deleted: the others go on.
            return new MessageClassification(reference, ClassificationStatus.Removed, []);
        }
        catch (AiException ex) when (ex.Failure is AiFailure.Rejected or AiFailure.Timeout or AiFailure.Unavailable or AiFailure.Unknown)
        {
            // May concern this message only, for example its size; the others are still tried.
            return new MessageClassification(reference, ClassificationStatus.Failed, [], Failure: ex.Failure)
            {
                FailureStatus = ex.StatusCode,
                FailureDetail = ex.Detail,
            };
        }
        catch (AiException ex)
        {
            // Concerns every message; remembered before the slot is freed, so no further request is sent.
            slots.GeneralFailure = ex;
            throw;
        }
        finally
        {
            if (acquired)
            {
                slots.Free.Release();
            }
        }
    }

    /// <summary>
    /// What the requests of one query share.
    /// </summary>
    /// <param name="count">How many requests may run at once.</param>
    private sealed class RequestSlots(int count) : IDisposable
    {
        /// <summary>
        /// The failure that concerns every message, once there is one.
        /// </summary>
        private volatile AiException? _generalFailure;

        /// <summary>
        /// Gets the free slots.
        /// </summary>
        public SemaphoreSlim Free { get; } = new(count);

        /// <summary>
        /// Gets or sets the failure that concerns every message.
        /// </summary>
        public AiException? GeneralFailure
        {
            get => _generalFailure;
            set => _generalFailure = value;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            Free.Dispose();
        }
    }
}
