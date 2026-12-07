using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Logging;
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
/// <param name="logger">The logger; optional.</param>
public sealed class AiMessageService(
    AiAnswers answers,
    IMessageRepository messages,
    AiResultCache cache,
    IAiResultStore store,
    ILogger<AiMessageService>? logger = null)
{
    /// <summary>
    /// The most pieces of text of an HTML message sent in one request.
    /// </summary>
    private const int MaxPiecesPerRequest = 60;

    /// <summary>
    /// The most characters of an HTML message sent in one request.
    /// </summary>
    private const int MaxRequestCharacters = 4000;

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
    public async IAsyncEnumerable<AiOutput> StreamAsync(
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
            ?? throw new InvalidOperationException($"Message {messageId} was not found.");
        if (task == AiMessageTask.Translate && !string.IsNullOrWhiteSpace(message.BodyHtml))
        {
            var plan = HtmlTranslationPlan.Create(message.BodyHtml);
            if (plan.Texts.Count > 0)
            {
                await foreach (var part in StreamHtmlAsync(target, plan, accountId, key, language, cancellationToken))
                {
                    yield return part;
                }

                yield break;
            }
        }

        var content = AiContentBuilder.Build(
            message, target.Profile.MaxInputCharacters, keepQuotes: task == AiMessageTask.Translate);
        if (content.IsTruncated)
        {
            yield return new AiOutput(AiOutputKind.InputTruncated);
        }

        var answer = new StringBuilder();
        var refused = false;
        var cut = false;
        var instructions = AiPrompts.System(task, language, content.Tag);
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
        var limit = target.Profile.MaxInputCharacters;
        var taken = 0;
        var characters = 0;
        while (taken < texts.Count && (taken == 0 || characters + texts[taken].Length <= limit))
        {
            characters += texts[taken].Length;
            taken++;
        }

        if (taken < texts.Count)
        {
            yield return new AiOutput(AiOutputKind.InputTruncated);
        }

        // First, so the caller knows this is a translation by pieces before any text arrives.
        yield return new AiOutput(AiOutputKind.Progress, Done: 0, Total: taken);
        var translations = new string?[texts.Count];
        var splits = new RequestBudget(MaxSplitRequests);
        var retries = new RequestBudget(MaxPieceRequests);
        var plain = new StringBuilder();
        var start = 0;
        while (start < taken)
        {
            var end = start;
            var size = 0;
            while (end < taken && end - start < MaxPiecesPerRequest && (end == start || size + texts[end].Length <= MaxRequestCharacters))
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
            yield return new AiOutput(AiOutputKind.Progress, Done: end, Total: taken);
        }

        LogUntranslated(plan, translations, taken);
        var result = plan.Apply(translations);
        if (result.Applied == 0)
        {
            yield break;
        }

        var untranslated = Math.Max(0, result.Skipped - (texts.Count - taken));
        yield return new AiOutput(AiOutputKind.Html, result.Html);
        if (untranslated > 0)
        {
            yield return new AiOutput(AiOutputKind.PartlyTranslated, Done: untranslated);
        }

        await RememberAsync(
            accountId,
            key,
            new AiResult(plain.ToString(), taken < texts.Count, false, result.Html, untranslated),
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
        if (cache.Get(key) is { } inMemory)
        {
            return inMemory;
        }

        try
        {
            var stored = await store.GetAsync(accountId, key.MessageId, key.Task, key.Language, cancellationToken);
            if (stored is not null)
            {
                cache.Set(key, stored);
            }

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
                if (segments.Count > MaxPiecesPerRequest || (segments is [var only] && only == texts[i]))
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
            catch (AiException ex)
            {
                // Retrying only improves a translation that is already there, so it must not turn it into an error.
                budget.RetriesFailed = true;
                logger?.LogWarning("Asking again for a piece of a translation failed: {Failure}", ex.Failure);
            }
        }
    }

    /// <summary>
    /// Logs how many of the pieces that were sent stay in the original language, and why; never their text.
    /// </summary>
    /// <param name="plan">The pieces of text of the message.</param>
    /// <param name="translations">The translations.</param>
    /// <param name="taken">How many pieces were sent.</param>
    private void LogUntranslated(HtmlTranslationPlan plan, string?[] translations, int taken)
    {
        var problems = Enumerable.Range(0, taken)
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
            taken,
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
