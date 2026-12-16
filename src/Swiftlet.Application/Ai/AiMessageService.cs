using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Swiftlet.Application.Messages;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Application.Ai;

/// <summary>
/// Asks the AI service about one message and keeps complete answers: in memory for this run and in the account database
/// for good, so only a request for a fresh answer asks the service again.
/// </summary>
/// <param name="answers">The connection to the service.</param>
/// <param name="messages">The message repository.</param>
/// <param name="cache">The recent answers.</param>
/// <param name="store">The answers kept in the account database.</param>
/// <param name="removals">Reports messages that were deleted while a request about them runs.</param>
/// <param name="logger">The logger; optional.</param>
public sealed class AiMessageService(
    AiAnswers answers,
    IMessageRepository messages,
    AiResultCache cache,
    IAiResultStore store,
    IMessageRemovals removals,
    ILogger<AiMessageService>? logger = null)
{
    /// <summary>
    /// The most parts of one piece of text that are translated between its markers in one request.
    /// </summary>
    private const int MaxSegmentsPerPiece = 60;

    /// <summary>
    /// How many extra requests one translation may spend on splitting batches the model answered without a list (two per
    /// split), so a model that never returns a list cannot cost a request per piece.
    /// </summary>
    private const int MaxSplitRequests = 30;

    /// <summary>
    /// How many extra requests one translation may spend on single pieces: asking one again, and translating one between
    /// its markers. Kept apart from <see cref="MaxSplitRequests"/>, so bad pieces early in a message cannot take away the
    /// splitting of a later batch.
    /// </summary>
    private const int MaxPieceRequests = 30;

    /// <summary>
    /// How the pieces are written into the request: readable characters stay unescaped.
    /// </summary>
    private static readonly JsonSerializerOptions PieceJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Streams the answer of a task about a message. A refused or interrupted answer is not kept.
    /// </summary>
    /// <param name="accountId">The account that owns the message.</param>
    /// <param name="messageId">The message.</param>
    /// <param name="task">The task.</param>
    /// <param name="language">The language of the answer.</param>
    /// <param name="fresh">Whether to ask again although an answer is kept.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The parts of the answer.</returns>
    /// <exception cref="MessageRemovedException">The message was deleted while the request ran.</exception>
    public async IAsyncEnumerable<AiOutput> StreamAsync(
        Guid accountId,
        Guid messageId,
        AiMessageTask task,
        AiLanguage language,
        bool fresh,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var watch = removals.Watch(messageId);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, watch.Token);
        await using var parts = StreamCoreAsync(accountId, messageId, task, language, fresh, linked.Token)
            .GetAsyncEnumerator(linked.Token);
        while (true)
        {
            bool has;
            try
            {
                has = await parts.MoveNextAsync();
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && watch.Token.IsCancellationRequested)
            {
                // Not the caller who stopped it: the message is gone, so nothing more is asked about it.
                throw new MessageRemovedException();
            }

            if (!has)
            {
                yield break;
            }

            yield return parts.Current;
        }
    }

    /// <summary>
    /// Streams the answer of a task about a message, without watching for its removal.
    /// </summary>
    /// <param name="accountId">The account that owns the message.</param>
    /// <param name="messageId">The message.</param>
    /// <param name="task">The task.</param>
    /// <param name="language">The language of the answer.</param>
    /// <param name="fresh">Whether to ask again although an answer is kept.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The parts of the answer.</returns>
    private async IAsyncEnumerable<AiOutput> StreamCoreAsync(
        Guid accountId,
        Guid messageId,
        AiMessageTask task,
        AiLanguage language,
        bool fresh,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var target = answers.RequireTarget(
            task == AiMessageTask.Summarize ? AiFeature.Summary : AiFeature.Translation);
        var key = new AiResultKey(messageId, task, language);
        if (!fresh && await FindKeptAsync(accountId, key, cancellationToken) is { } kept)
        {
            foreach (var part in Replay(kept))
            {
                yield return part;
            }

            yield break;
        }

        var message = await messages.GetAsync(accountId, messageId, cancellationToken)
            ?? throw new MessageRemovedException();
        if (message.IsDeletePending && message.PendingMoveFolderId is null)
        {
            // Deleted before the request could be watched.
            throw new MessageRemovedException();
        }

        if (task == AiMessageTask.Translate && !string.IsNullOrWhiteSpace(message.BodyHtml))
        {
            var plan = HtmlTranslationPlan.Create(message.BodyHtml, RequestSize(target));
            if (plan.Texts.Count > 0)
            {
                await foreach (var part in StreamHtmlAsync(target, plan, accountId, key, language, cancellationToken))
                {
                    yield return part;
                }

                yield break;
            }
        }

        if (task == AiMessageTask.Translate)
        {
            var parts = AiContentBuilder.BuildTranslationParts(message, RequestSize(target));
            if (parts.Count > 1)
            {
                await foreach (var part in StreamPartsAsync(target, parts, accountId, key, language, cancellationToken))
                {
                    yield return part;
                }

                yield break;
            }
        }

        // A translation gets here only when the whole message fits into one request.
        var content = AiContentBuilder.Build(
            message,
            task == AiMessageTask.Translate ? int.MaxValue : target.Profile.MaxInputCharacters,
            keepQuotes: task == AiMessageTask.Translate);
        if (content.IsTruncated)
        {
            yield return new AiOutput(AiOutputKind.InputTruncated);
        }

        var answer = new StringBuilder();
        var refused = false;
        var cut = false;
        var instructions = AiPrompts.System(task, language, content.Tag);
        if (task == AiMessageTask.Translate)
        {
            RequireStillTarget(target);
        }

        await foreach (var part in answers.AskAsync(target, instructions, content.Text, cancellationToken))
        {
            answer.Append(part.Text);
            refused |= part.Kind == AiOutputKind.Refused;
            cut |= part.Kind == AiOutputKind.OutputTruncated;
            yield return part;
        }

        if (!refused && !string.IsNullOrWhiteSpace(answer.ToString()))
        {
            await RememberAsync(accountId, key, new AiResult(answer.ToString(), content.IsTruncated, cut), cancellationToken);
        }
    }

    /// <summary>
    /// Gets the kept translation of a message. No service is needed or asked.
    /// </summary>
    /// <param name="accountId">The account that owns the message.</param>
    /// <param name="messageId">The message.</param>
    /// <param name="language">The language of the translation.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The translation, or <see langword="null"/> when none is kept.</returns>
    public Task<AiResult?> FindTranslationAsync(
        Guid accountId,
        Guid messageId,
        AiLanguage language,
        CancellationToken cancellationToken = default)
    {
        return FindKeptAsync(accountId, new AiResultKey(messageId, AiMessageTask.Translate, language), cancellationToken);
    }

    /// <summary>
    /// Gets how many characters of a message one request of a translation carries.
    /// </summary>
    /// <param name="target">The service.</param>
    /// <returns>The number of characters.</returns>
    private static int RequestSize(AiTarget target)
    {
        var characters = target.Profile.TranslationSegment switch
        {
            AiTranslationSegment.Small => 2000,
            AiTranslationSegment.Large => 8000,
            _ => 4000,
        };
        return Math.Min(target.Profile.MaxInputCharacters, characters);
    }

    /// <summary>
    /// Gets how many pieces of text of an HTML message one request carries at most.
    /// </summary>
    /// <param name="target">The service.</param>
    /// <returns>The number of pieces.</returns>
    private static int PiecesPerRequest(AiTarget target)
    {
        return target.Profile.TranslationSegment switch
        {
            AiTranslationSegment.Small => 30,
            AiTranslationSegment.Large => 120,
            _ => 60,
        };
    }

    /// <summary>
    /// Makes sure the user has not taken the service away from translating since the work began.
    /// </summary>
    /// <param name="target">The service the work began with.</param>
    /// <exception cref="AiException">Translating uses another service now, or none.</exception>
    private void RequireStillTarget(AiTarget target)
    {
        if (!answers.IsStillTarget(AiFeature.Translation, target))
        {
            throw new AiException(AiFailure.NotConfigured);
        }
    }

    /// <summary>
    /// Translates a long plain-text message part by part, in order, streaming the text as it arrives. A part without an
    /// answer stays in its language.
    /// </summary>
    /// <param name="target">The service.</param>
    /// <param name="parts">The parts of the message.</param>
    /// <param name="accountId">The account that owns the message.</param>
    /// <param name="key">The key under which a complete answer is kept.</param>
    /// <param name="language">The language to translate into.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The parts of the answer.</returns>
    private async IAsyncEnumerable<AiOutput> StreamPartsAsync(
        AiTarget target,
        IReadOnlyList<AiMailPart> parts,
        Guid accountId,
        AiResultKey key,
        AiLanguage language,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var answer = new StringBuilder();
        var separator = string.Empty;
        var untranslated = 0;
        var cut = false;
        for (var i = 0; i < parts.Count; i++)
        {
            RequireStillTarget(target);
            var content = parts[i].Content;
            var instructions = AiPrompts.TranslatePart(language, content.Tag, isFirst: i == 0);

            // The whitespace around an answer is the model's; between parts the original one is used.
            var started = false;
            var held = string.Empty;
            await foreach (var output in answers.AskAsync(target, instructions, content.Text, cancellationToken))
            {
                if (output.Kind == AiOutputKind.Refused)
                {
                    yield return output;
                    yield break;
                }

                if (output.Kind == AiOutputKind.OutputTruncated)
                {
                    cut = true;
                    continue;
                }

                var text = held + output.Text;
                if (!started)
                {
                    text = text.TrimStart();
                }

                var visible = text.TrimEnd();
                held = text[visible.Length..];
                if (visible.Length == 0)
                {
                    continue;
                }

                if (!started)
                {
                    started = true;
                    visible = separator + visible;
                }

                answer.Append(visible);
                yield return new AiOutput(AiOutputKind.Text, visible);
            }

            if (!started)
            {
                untranslated++;
                var original = separator + parts[i].Body;
                answer.Append(original);
                yield return new AiOutput(AiOutputKind.Text, original);
            }

            // English needs a space where Chinese was cut between two sentences without one. Elsewhere a cut without
            // whitespace may be inside a link, which must stay whole.
            separator = parts[i].Separator.Length == 0 && language == AiLanguage.English
                && AiTextChunker.EndsWideSentence(parts[i].Body)
                    ? " "
                    : parts[i].Separator;
        }

        if (untranslated > 0)
        {
            yield return new AiOutput(AiOutputKind.PartlyTranslated, Done: untranslated);
        }

        if (cut)
        {
            yield return new AiOutput(AiOutputKind.OutputTruncated);
        }

        if (untranslated < parts.Count)
        {
            await RememberAsync(
                accountId, key, new AiResult(answer.ToString(), false, cut, Untranslated: untranslated), cancellationToken);
        }
    }

    /// <summary>
    /// Translates an HTML message piece by piece and puts the translations back into it.
    /// </summary>
    /// <param name="target">The service.</param>
    /// <param name="plan">The pieces of text of the message.</param>
    /// <param name="accountId">The account that owns the message.</param>
    /// <param name="key">The key under which a complete answer is kept.</param>
    /// <param name="language">The language to translate into.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The parts of the answer.</returns>
    private async IAsyncEnumerable<AiOutput> StreamHtmlAsync(
        AiTarget target,
        HtmlTranslationPlan plan,
        Guid accountId,
        AiResultKey key,
        AiLanguage language,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var texts = plan.Texts;
        var requestSize = RequestSize(target);
        var piecesPerRequest = PiecesPerRequest(target);

        // First, so the caller knows this is a translation by pieces before any text arrives.
        yield return new AiOutput(AiOutputKind.Progress, Done: 0, Total: texts.Count);
        var translations = new string?[texts.Count];
        var splits = new RequestBudget(MaxSplitRequests);
        var retries = new RequestBudget(MaxPieceRequests);
        var plain = new StringBuilder();
        var start = 0;
        while (start < texts.Count)
        {
            var end = start;
            var size = 0;
            while (end < texts.Count && end - start < piecesPerRequest && (end == start || size + texts[end].Length <= requestSize))
            {
                size += texts[end].Length;
                end++;
            }

            var batch = await TranslateBatchAsync(target, language, [.. texts.Skip(start).Take(end - start)], splits, cancellationToken);
            if (batch.IsRefused)
            {
                yield return new AiOutput(AiOutputKind.Refused);
                yield break;
            }

            for (var i = start; i < end; i++)
            {
                translations[i] = batch.Translations[i - start];
            }

            await RetryPiecesAsync(target, language, plan, translations, start..end, retries, cancellationToken);
            var piece = new StringBuilder();
            for (var i = start; i < end; i++)
            {
                // Only what also goes into the message: a rejected translation is not shown or copied as text either.
                if (translations[i] is { } translated && plan.Check(i, translated) == HtmlTranslationProblem.None)
                {
                    piece.Append(HtmlTranslationPlan.PlainText(translated)).Append("\n\n");
                }
            }

            plain.Append(piece);
            if (piece.Length > 0)
            {
                yield return new AiOutput(AiOutputKind.Text, piece.ToString());
            }

            start = end;
            yield return new AiOutput(AiOutputKind.Progress, Done: end, Total: texts.Count);
        }

        LogUntranslated(plan, translations);
        var result = plan.Apply(translations, spaceAfterSentences: language == AiLanguage.English);
        if (result.Applied == 0)
        {
            yield break;
        }

        var untranslated = result.Skipped;
        yield return new AiOutput(AiOutputKind.Html, result.Html);
        if (untranslated > 0)
        {
            yield return new AiOutput(AiOutputKind.PartlyTranslated, Done: untranslated);
        }

        await RememberAsync(
            accountId,
            key,
            new AiResult(plain.ToString(), false, false, result.Html, untranslated),
            cancellationToken);
    }

    /// <summary>
    /// Gets the kept answer from memory or, failing that, from the account database.
    /// </summary>
    /// <param name="accountId">The account that owns the message.</param>
    /// <param name="key">The key of the answer in memory.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The answer, or <see langword="null"/> when none is kept.</returns>
    private async Task<AiResult?> FindKeptAsync(Guid accountId, AiResultKey key, CancellationToken cancellationToken)
    {
        if (cache.Get(key) is { } inMemory && IsUsable(key, inMemory))
        {
            return inMemory;
        }

        try
        {
            var stored = await store.GetAsync(accountId, key.MessageId, key.Task, key.Language, cancellationToken);
            if (stored is null || !IsUsable(key, stored))
            {
                return null;
            }

            cache.Set(key, stored);
            return stored;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A stored answer is only a saving: when the database cannot be read, the service is asked as before.
            logger?.LogWarning(ex, "A stored AI answer could not be read");
            return null;
        }
    }

    /// <summary>
    /// Determines whether a kept answer is still shown. Earlier versions translated only the beginning of a long
    /// message; such a translation is made again, whole, when asked for.
    /// </summary>
    /// <param name="key">The key of the answer.</param>
    /// <param name="result">The answer.</param>
    /// <returns><see langword="false"/> for a translation of a cut message.</returns>
    private static bool IsUsable(AiResultKey key, AiResult result)
    {
        return key.Task != AiMessageTask.Translate || !result.IsInputTruncated;
    }

    /// <summary>
    /// Keeps a complete answer in memory and in the account database, replacing an earlier one.
    /// </summary>
    /// <param name="accountId">The account that owns the message.</param>
    /// <param name="key">The key of the answer.</param>
    /// <param name="result">The answer.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the answer is kept.</returns>
    private async Task RememberAsync(Guid accountId, AiResultKey key, AiResult result, CancellationToken cancellationToken)
    {
        cache.Set(key, result);
        try
        {
            await store.SaveAsync(accountId, key.MessageId, key.Task, key.Language, result, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The answer is already shown and kept in memory; failing to store it must not turn it into an error.
            logger?.LogWarning(ex, "An AI answer could not be stored");
        }
    }

    /// <summary>
    /// Turns a kept answer into the parts a request streams. The HTML comes before the text, so a caller never shows the
    /// text of a translation that has a layout.
    /// </summary>
    /// <param name="kept">The answer.</param>
    /// <returns>The parts.</returns>
    private static IEnumerable<AiOutput> Replay(AiResult kept)
    {
        if (kept.IsInputTruncated)
        {
            yield return new AiOutput(AiOutputKind.InputTruncated);
        }

        if (kept.Html is not null)
        {
            yield return new AiOutput(AiOutputKind.Html, kept.Html);
        }

        yield return new AiOutput(AiOutputKind.Text, kept.Text);
        if (kept.Untranslated > 0)
        {
            yield return new AiOutput(AiOutputKind.PartlyTranslated, Done: kept.Untranslated);
        }

        if (kept.IsOutputTruncated)
        {
            yield return new AiOutput(AiOutputKind.OutputTruncated);
        }
    }

    /// <summary>
    /// Asks once more, one piece per request, for the pieces of a batch whose translation cannot be used, as far as the
    /// budget allows. A piece that still has different markers is then translated between them, so the model never sees
    /// a marker. A failing service ends the retries but not the translation, which is complete apart from them.
    /// </summary>
    /// <param name="target">The service.</param>
    /// <param name="language">The language to translate into.</param>
    /// <param name="plan">The pieces of text of the message.</param>
    /// <param name="translations">The translations so far; better ones are put into it.</param>
    /// <param name="batch">The pieces of the batch.</param>
    /// <param name="budget">How many requests for single pieces may still be made.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the pieces were asked again.</returns>
    private async Task RetryPiecesAsync(
        AiTarget target,
        AiLanguage language,
        HtmlTranslationPlan plan,
        string?[] translations,
        Range batch,
        RequestBudget budget,
        CancellationToken cancellationToken)
    {
        var texts = plan.Texts;
        for (var i = batch.Start.Value; i < batch.End.Value; i++)
        {
            if (budget.RetriesFailed || budget.Remaining < 1)
            {
                return;
            }

            if (plan.Check(i, translations[i]) == HtmlTranslationProblem.None)
            {
                continue;
            }

            try
            {
                budget.Remaining--;
                var retry = await TranslateBatchAsync(target, language, [texts[i]], new RequestBudget(0), cancellationToken);

                // A refusal, another answer without a list, or a blank one keeps what the batch gave: a translation with
                // different markers can still be mended below, a blank one cannot.
                if (!retry.IsRefused && retry.Translations[0] is { } translated
                    && (!string.IsNullOrWhiteSpace(translated) || translations[i] is null))
                {
                    translations[i] = translated;
                }

                if (budget.Remaining < 1 || plan.Check(i, translations[i]) != HtmlTranslationProblem.MarkerMismatch)
                {
                    continue;
                }

                // Not when it would be a long list of its own, or the very request that was just made.
                var segments = plan.Segments(i);
                if (segments.Count > MaxSegmentsPerPiece || (segments is [var only] && only == texts[i]))
                {
                    continue;
                }

                budget.Remaining--;
                var parts = await TranslateBatchAsync(target, language, segments, new RequestBudget(0), cancellationToken);
                if (!parts.IsRefused
                    && plan.Compose(i, parts.Translations) is { } composed
                    && plan.Check(i, composed) == HtmlTranslationProblem.None)
                {
                    translations[i] = composed;
                    logger?.LogInformation("A piece was translated between its markers");
                }
            }
            catch (AiException ex) when (ex.Failure != AiFailure.NotConfigured)
            {
                // NotConfigured is not caught: the service was taken away, so nothing of this translation is kept.
                // Retrying only improves a translation that is already there, so it must not turn it into an error.
                budget.RetriesFailed = true;
                logger?.LogWarning("Asking again for a piece of a translation failed: {Failure}", ex.Failure);
            }
        }
    }

    /// <summary>
    /// Logs how many of the pieces stay in the original language, and why; never their text.
    /// </summary>
    /// <param name="plan">The pieces of text of the message.</param>
    /// <param name="translations">The translations, one per piece.</param>
    private void LogUntranslated(HtmlTranslationPlan plan, string?[] translations)
    {
        var problems = Enumerable.Range(0, translations.Length)
            .Select(i => plan.Check(i, translations[i]))
            .Where(p => p != HtmlTranslationProblem.None)
            .ToList();
        if (problems.Count == 0)
        {
            return;
        }

        logger?.LogWarning(
            "{Untranslated} of {Total} pieces stayed untranslated: {NoList} without a list, {Empty} empty, {Mismatch} with different markers",
            problems.Count,
            translations.Length,
            problems.Count(p => p == HtmlTranslationProblem.Missing),
            problems.Count(p => p == HtmlTranslationProblem.Empty),
            problems.Count(p => p == HtmlTranslationProblem.MarkerMismatch));
    }

    /// <summary>
    /// Translates some pieces in one request; when the model does not answer with a matching list, the pieces are
    /// split in two and asked again, and a single piece that still fails stays untranslated.
    /// </summary>
    /// <param name="target">The service.</param>
    /// <param name="language">The language to translate into.</param>
    /// <param name="pieces">The pieces.</param>
    /// <param name="budget">How many extra requests may still be made.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The translations, <see langword="null"/> for a piece without one.</returns>
    private async Task<PieceBatch> TranslateBatchAsync(
        AiTarget target,
        AiLanguage language,
        IReadOnlyList<string> pieces,
        RequestBudget budget,
        CancellationToken cancellationToken)
    {
        RequireStillTarget(target);
        var wrapped = AiContentBuilder.Wrap("pieces", JsonSerializer.Serialize(pieces, PieceJson));
        var instructions = AiPrompts.TranslatePieces(language, wrapped.Tag);
        var reply = new StringBuilder();
        await foreach (var part in answers.AskAsync(target, instructions, wrapped.Text, cancellationToken))
        {
            if (part.Kind == AiOutputKind.Refused)
            {
                return new PieceBatch([], true);
            }

            reply.Append(part.Text);
        }

        if (ParsePieces(reply.ToString(), pieces.Count) is { } parsed)
        {
            return new PieceBatch(parsed, false);
        }

        if (pieces.Count == 1 || budget.Remaining < 2)
        {
            return new PieceBatch([.. new string?[pieces.Count]], false);
        }

        budget.Remaining -= 2;
        var half = pieces.Count / 2;
        var first = await TranslateBatchAsync(target, language, [.. pieces.Take(half)], budget, cancellationToken);
        if (first.IsRefused)
        {
            return first;
        }

        var second = await TranslateBatchAsync(target, language, [.. pieces.Skip(half)], budget, cancellationToken);
        return second.IsRefused ? second : new PieceBatch([.. first.Translations, .. second.Translations], false);
    }

    /// <summary>
    /// Reads the list of translated strings out of an answer.
    /// </summary>
    /// <param name="reply">The answer, possibly with text around the list.</param>
    /// <param name="expected">How many strings the list must have.</param>
    /// <returns>The strings, or <see langword="null"/> when the answer is not a list of that length.</returns>
    internal static string?[]? ParsePieces(string reply, int expected)
    {
        var start = reply.IndexOf('[', StringComparison.Ordinal);
        for (var attempts = 0; start >= 0 && attempts < 8; attempts++)
        {
            if (ReadList(reply.AsSpan(start), expected) is { } list)
            {
                return list;
            }

            start = reply.IndexOf('[', start + 1);
        }

        return null;
    }

    /// <summary>
    /// Reads the first JSON value of a text as a list of strings; whatever follows it is ignored.
    /// </summary>
    /// <param name="text">The text, starting at a bracket.</param>
    /// <param name="expected">How many strings the list must have.</param>
    /// <returns>The strings, or <see langword="null"/> when it is not a list of that length.</returns>
    private static string?[]? ReadList(ReadOnlySpan<char> text, int expected)
    {
        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text.ToString()));
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() != expected)
            {
                return null;
            }

            var result = new string?[expected];
            var index = 0;
            foreach (var item in root.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                result[index++] = item.GetString();
            }

            return result;
        }
        catch (JsonException)
        {
            // Not a list here (for example "[1]" in the chatter around it): the caller tries the next bracket.
            return null;
        }
    }

    /// <summary>
    /// The extra requests of one kind a translation may still make.
    /// </summary>
    private sealed class RequestBudget(int remaining)
    {
        /// <summary>
        /// Gets or sets a value indicating whether asking a piece again failed, so no other piece is asked again.
        /// </summary>
        public bool RetriesFailed { get; set; }

        /// <summary>
        /// Gets or sets how many extra requests are left.
        /// </summary>
        public int Remaining { get; set; } = remaining;
    }

    /// <summary>
    /// The translations of a request.
    /// </summary>
    /// <param name="Translations">The translations, <see langword="null"/> for a piece without one.</param>
    /// <param name="IsRefused">Whether the model declined.</param>
    private sealed record PieceBatch(IReadOnlyList<string?> Translations, bool IsRefused);
}
