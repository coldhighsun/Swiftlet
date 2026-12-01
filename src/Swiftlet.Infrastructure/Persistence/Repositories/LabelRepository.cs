using Microsoft.EntityFrameworkCore;
using Swiftlet.Application.Logging;
using Swiftlet.Domain.Labels;

namespace Swiftlet.Infrastructure.Persistence.Repositories;

/// <summary>
/// EF Core implementation of <see cref="ILabelRepository"/>.
/// </summary>
/// <param name="context">The database context.</param>
/// <param name="names">Remembers the names shown in the log; optional.</param>
internal sealed class LabelRepository(GlobalDbContext context, LogNames? names = null) : ILabelRepository
{
    /// <inheritdoc />
    public async Task AddAsync(Label label, CancellationToken cancellationToken = default)
    {
        // A new label goes to the end of its level.
        var last = await context.Labels.MaxAsync(l => (int?)l.SortOrder, cancellationToken);
        label.MoveTo(last is { } value ? value + 1 : 0);
        context.Labels.Add(label);
        await context.SaveChangesAsync(cancellationToken);
        names?.RememberLabel(label.Id, label.Name);
    }

    /// <inheritdoc />
    public async Task<Label?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var label = await context.Labels.FirstOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (label is not null)
        {
            names?.RememberLabel(label.Id, label.Name);
        }

        return label;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Label>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var labels = await context.Labels.ToListAsync(cancellationToken);
        foreach (var label in labels)
        {
            names?.RememberLabel(label.Id, label.Name);
        }

        // Sorted in memory because SQLite's default collation is case-sensitive and ASCII-only.
        return labels.OrderBy(l => l.SortOrder).ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <inheritdoc />
    public async Task ReorderAsync(IReadOnlyList<Guid> orderedIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(orderedIds);

        // One transaction so a failure part-way never leaves a half-numbered list. Column-only updates keep tracked
        // label entities of this context untouched.
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        for (var i = 0; i < orderedIds.Count; i++)
        {
            var id = orderedIds[i];
            var order = i;
            await context.Labels.Where(l => l.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.SortOrder, order), cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> NameExistsAsync(string name, Guid? exceptId, CancellationToken cancellationToken = default)
    {
        var trimmed = (name ?? string.Empty).Trim();
        var candidates = await context.Labels
            .Where(l => exceptId == null || l.Id != exceptId)
            .Select(l => l.Name)
            .ToListAsync(cancellationToken);

        // Compared in memory because SQLite's lower() and NOCASE only fold ASCII.
        return candidates.Exists(existing => string.Equals(existing.Trim(), trimmed, StringComparison.OrdinalIgnoreCase));
    }

    /// <inheritdoc />
    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        // Bulk delete relies on the join table's cascade; messages are untouched.
        await context.Labels.Where(l => l.Id == id).ExecuteDeleteAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        await context.SaveChangesAsync(cancellationToken);
    }
}
