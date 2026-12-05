using Microsoft.EntityFrameworkCore;
using Swiftlet.Application.Ai;

namespace Swiftlet.Infrastructure.Persistence.Repositories;

/// <summary>
/// EF Core implementation of <see cref="IAiResultStore"/> on the per-account databases.
/// </summary>
/// <param name="contexts">The scope's account database contexts.</param>
internal sealed class AiResultStore(AccountContextProvider contexts) : IAiResultStore
{
    /// <inheritdoc />
    public async Task<AiResult?> GetAsync(
        Guid accountId,
        Guid messageId,
        AiMessageTask task,
        AiLanguage language,
        CancellationToken cancellationToken = default)
    {
        var context = await contexts.GetAsync(accountId, cancellationToken);
        var row = await context.AiResults.AsNoTracking()
            .FirstOrDefaultAsync(r => r.MessageId == messageId && r.Task == task && r.Language == language, cancellationToken);
        return row is null
            ? null
            : new AiResult(row.Text, row.IsInputTruncated, row.IsOutputTruncated, row.Html, row.Untranslated);
    }

    /// <inheritdoc />
    public async Task SaveAsync(
        Guid accountId,
        Guid messageId,
        AiMessageTask task,
        AiLanguage language,
        AiResult result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        var context = await contexts.GetAsync(accountId, cancellationToken);
        var row = new AiResultRow
        {
            MessageId = messageId,
            Task = task,
            Language = language,
            Text = result.Text,
            Html = result.Html,
            IsInputTruncated = result.IsInputTruncated,
            IsOutputTruncated = result.IsOutputTruncated,
            Untranslated = result.Untranslated,
            CreatedAt = DateTimeOffset.UtcNow,
        };

        // One transaction, so two windows saving the same answer at once cannot both insert, and a failure keeps the old one.
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await context.AiResults
                .Where(r => r.MessageId == messageId && r.Task == task && r.Language == language)
                .ExecuteDeleteAsync(cancellationToken);
            context.AiResults.Add(row);
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            // The context is shared with the scope: only this row is let go, not what others track.
            context.Entry(row).State = EntityState.Detached;
        }
    }
}
