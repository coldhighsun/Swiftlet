using Microsoft.EntityFrameworkCore;
using Swiftlet.Application.Logging;
using Swiftlet.Domain.Folders;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Infrastructure.Persistence.Repositories;

/// <summary>
/// EF Core implementation of <see cref="IFolderRepository"/> on the per-account databases.
/// </summary>
/// <param name="contexts">The scope's account database contexts.</param>
/// <param name="names">Remembers the names shown in the log; optional.</param>
internal sealed class FolderRepository(AccountContextProvider contexts, LogNames? names = null) : IFolderRepository
{
    /// <inheritdoc />
    public async Task AddAsync(MailFolder folder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var context = await contexts.GetAsync(folder.AccountId, cancellationToken);
        context.Folders.Add(folder);
        await context.SaveChangesAsync(cancellationToken);
        names?.RememberFolder(folder.Id, folder.FullName);
    }

    /// <inheritdoc />
    public async Task<MailFolder?> GetAsync(Guid accountId, Guid id, CancellationToken cancellationToken = default)
    {
        var context = await contexts.GetAsync(accountId, cancellationToken);
        var folder = await context.Folders.FirstOrDefaultAsync(f => f.Id == id, cancellationToken);
        if (folder is not null)
        {
            names?.RememberFolder(folder.Id, folder.FullName);
        }

        return folder;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MailFolder>> GetByAccountAsync(
        Guid accountId,
        CancellationToken cancellationToken = default)
    {
        var context = await contexts.GetAsync(accountId, cancellationToken);
        var folders = await context.Folders
            .Where(f => f.AccountId == accountId)
            .OrderBy(f => f.FullName)
            .ToListAsync(cancellationToken);
        foreach (var folder in folders)
        {
            names?.RememberFolder(folder.Id, folder.FullName);
        }

        return folders;
    }

    /// <inheritdoc />
    public async Task DeleteAsync(Guid accountId, Guid id, CancellationToken cancellationToken = default)
    {
        var context = await contexts.GetAsync(accountId, cancellationToken);

        // Entities tracked earlier in this scope are forgotten first: removing a tracked folder would cascade to tracked messages
        // whose rows the caller already deleted, and the resulting DELETE statements would find nothing to delete.
        foreach (var entry in context.ChangeTracker.Entries().Where(e => e.Entity is MailMessage m && m.FolderId == id).ToList())
        {
            entry.State = EntityState.Detached;
        }

        foreach (var entry in context.ChangeTracker.Entries<MailFolder>().Where(e => e.Entity.Id == id).ToList())
        {
            entry.State = EntityState.Detached;
        }

        await context.Folders.Where(f => f.Id == id).ExecuteDeleteAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        await contexts.SaveChangesAsync(cancellationToken);
    }
}
