using Microsoft.EntityFrameworkCore;
using Swiftlet.Domain.Drafts;

namespace Swiftlet.Infrastructure.Persistence.Repositories;

/// <summary>
/// EF Core implementation of <see cref="ILocalDraftRepository"/>.
/// </summary>
/// <param name="context">The global database context.</param>
internal sealed class LocalDraftRepository(GlobalDbContext context) : ILocalDraftRepository
{
    /// <inheritdoc />
    public async Task SaveAsync(LocalDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);

        // Column-only statements keep tracked entities out of it, so the content is never held by the context.
        var updated = await context.LocalDrafts
            .Where(d => d.Id == draft.Id)
            .ExecuteUpdateAsync(
                s => s.SetProperty(d => d.Subject, draft.Subject)
                    .SetProperty(d => d.Recipients, draft.Recipients)
                    .SetProperty(d => d.Preview, draft.Preview)
                    .SetProperty(d => d.HasAttachments, draft.HasAttachments)
                    .SetProperty(d => d.UpdatedAt, draft.UpdatedAt)
                    .SetProperty(d => d.Content, draft.Content),
                cancellationToken);
        if (updated == 0)
        {
            context.LocalDrafts.Add(draft);
            await context.SaveChangesAsync(cancellationToken);
            context.Entry(draft).State = EntityState.Detached;
        }
    }

    /// <inheritdoc />
    public async Task<LocalDraft?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await context.LocalDrafts.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<LocalDraftSummary>> GetByAccountAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var rows = await context.LocalDrafts
            .AsNoTracking()
            .Where(d => d.AccountId == accountId)
            .Select(d => new LocalDraftSummary(d.Id, d.AccountId, d.Subject, d.Recipients, d.UpdatedAt, d.Preview, d.HasAttachments))
            .ToListAsync(cancellationToken);

        // Sorted in memory because the time is stored as a converted value.
        return rows.OrderByDescending(d => d.UpdatedAt).ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<Guid, int>> CountByAccountAsync(CancellationToken cancellationToken = default)
    {
        return await context.LocalDrafts
            .GroupBy(d => d.AccountId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
    }

    /// <inheritdoc />
    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await context.LocalDrafts.Where(d => d.Id == id).ExecuteDeleteAsync(cancellationToken);
    }
}
