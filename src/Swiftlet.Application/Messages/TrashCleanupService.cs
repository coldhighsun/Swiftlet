using Swiftlet.Application.Abstractions;
using Swiftlet.Domain.Accounts;
using Swiftlet.Domain.Folders;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Application.Messages;

/// <summary>
/// What one batch of the automatic Trash or Junk cleanup did.
/// </summary>
/// <param name="FolderName">The full name of the cleaned folder.</param>
/// <param name="Deleted">The number of messages deleted on the server.</param>
/// <param name="Remaining">How many expired messages are still waiting.</param>
public sealed record TrashCleanupResult(string FolderName, int Deleted, int Remaining);

/// <summary>
/// Permanently deletes the messages that have been in an account's Trash or Junk folder longer than the account keeps
/// them, including ones that were never downloaded.
/// </summary>
/// <param name="folders">The folder repository.</param>
/// <param name="messages">The message repository.</param>
/// <param name="timeProvider">The clock.</param>
public sealed class TrashCleanupService(IFolderRepository folders, IMessageRepository messages, TimeProvider timeProvider)
{
    /// <summary>
    /// The largest number of messages deleted per batch, so syncs waiting for the account are not blocked for long.
    /// </summary>
    public const int BatchSize = 100;

    /// <summary>
    /// Records what the Trash holds and deletes the next expired messages.
    /// The caller must hold the account's <see cref="Sync.SyncCoordinator"/> lock so no sync changes the folder meanwhile.
    /// A failure is thrown and leaves the cached messages as they are; a later call tries again.
    /// </summary>
    /// <param name="session">The IMAP session.</param>
    /// <param name="account">The account.</param>
    /// <param name="role">The role of the folder to clean, <see cref="FolderRole.Trash"/> or <see cref="FolderRole.Junk"/>.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The batch result, or <see langword="null"/> when nothing was deleted.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The role is neither Trash nor Junk.</exception>
    /// <exception cref="MailOperationRejectedException">The server refused the operation.</exception>
    /// <exception cref="NotSupportedException">The server lacks a feature needed to delete safely.</exception>
    public async Task<TrashCleanupResult?> ProcessBatchAsync(
        IImapSession session,
        MailAccount account,
        FolderRole role,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(account);

        var isJunk = role switch
        {
            FolderRole.Trash => false,
            FolderRole.Junk => true,
            _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Only Trash and Junk are cleaned up."),
        };
        var (retentionDays, cleanupEnabledAt) = isJunk
            ? (account.JunkRetentionDays, account.JunkCleanupEnabledAt)
            : (account.TrashRetentionDays, account.TrashCleanupEnabledAt);
        if (retentionDays is not { } days || cleanupEnabledAt is not { } enabledAt)
        {
            return null;
        }

        // For Trash the same folder a deletion moves messages to.
        // For Junk the folder chosen in the account settings, else the one the server marks.
        var accountFolders = await folders.GetByAccountAsync(account.Id, cancellationToken);
        var target = isJunk
            ? JunkFolderResolver.Resolve(account, accountFolders)
            : accountFolders.FirstOrDefault(f => f.Role == role && !f.IsDeletedOnServer);

        // UIDs are only meaningful within one UIDVALIDITY epoch; after a change the next sync resets the folder first.
        if (target?.UidValidity is not { } cachedValidity
            || await session.GetUidValidityAsync(target.FullName, cancellationToken) != cachedValidity)
        {
            return null;
        }

        var onServer = await session.ListUidsBetweenAsync(target.FullName, 0, uint.MaxValue, cancellationToken);
        var highestUid = onServer.Count == 0 ? 0 : onServer[^1];
        var now = timeProvider.GetUtcNow();
        var retention = TimeSpan.FromDays(days);
        var through = isJunk
            ? target.ObserveJunk(highestUid, now, enabledAt, retention)
            : target.ObserveTrash(highestUid, now, enabledAt, retention);
        await folders.SaveChangesAsync(cancellationToken);

        // A message the user is restoring or deleting is left to the background deletion.
        var leaving = (await messages.GetPendingUidsAsync(account.Id, target.Id, cancellationToken)).ToHashSet();
        var expired = onServer.Where(u => u <= through && !leaving.Contains(u)).ToList();
        if (expired.Count == 0)
        {
            return null;
        }

        var batch = expired.Take(BatchSize).ToList();
        await session.DeleteMessagesAsync(target.FullName, batch, null, cancellationToken);

        // Only after the server confirmed.
        var cached = await messages.GetByUidsAsync(account.Id, target.Id, batch, cancellationToken);
        await messages.DeleteRangeAsync(account.Id, [.. cached.Select(c => c.Id)], cancellationToken);
        return new TrashCleanupResult(target.FullName, batch.Count, expired.Count - batch.Count);
    }
}
