using Swiftlet.Domain.Accounts;
using Swiftlet.Domain.Folders;

namespace Swiftlet.Application.Messages;

/// <summary>
/// Determines which folder holds the junk mail of an account.
/// </summary>
public static class JunkFolderResolver
{
    /// <summary>
    /// Tells whether a folder may serve as the junk folder. The junk folder is cleaned up by deleting its mail
    /// permanently, so the folders that hold mail the user keeps (inbox, sent, drafts, archive, all mail) and the Trash,
    /// which has a cleanup of its own, are never usable, whatever is stored for the account.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <returns><see langword="true"/> if the folder is listed by the server and has a role that allows it.</returns>
    public static bool IsUsable(MailFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return !folder.IsDeletedOnServer
            && folder.Role is not (FolderRole.Inbox or FolderRole.Drafts or FolderRole.Sent or FolderRole.Trash
                or FolderRole.Archive or FolderRole.AllMail);
    }

    /// <summary>
    /// Gets the junk folder of an account: the folder chosen in the account settings, or, with none chosen, the one
    /// the server marks as junk. A chosen folder that is not among the folders is never replaced by another one, so
    /// nothing is deleted from a folder the user did not name. A chosen folder that is not usable (see
    /// <see cref="IsUsable"/>) or that is also the account's archive folder counts as missing, because the cleanup would
    /// delete mail the user keeps.
    /// </summary>
    /// <param name="account">The account.</param>
    /// <param name="folders">The cached folders of the account.</param>
    /// <returns>The folder, or <see langword="null"/> if the account has no usable junk folder.</returns>
    public static MailFolder? Resolve(MailAccount account, IEnumerable<MailFolder> folders)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(folders);

        // A folder the server no longer lists cannot be cleaned.
        var own = folders.Where(f => f.AccountId == account.Id && !f.IsDeletedOnServer).ToList();
        if (account.JunkFolderName is { } chosen)
        {
            var folder = own.FirstOrDefault(f => string.Equals(f.FullName, chosen, StringComparison.Ordinal));
            var isArchive = string.Equals(chosen, account.ArchiveFolderName, StringComparison.Ordinal);
            return folder is not null && IsUsable(folder) && !isArchive ? folder : null;
        }

        return Automatic(own);
    }

    /// <summary>
    /// Gets the folder used when none is chosen: the one the server marks as junk.
    /// </summary>
    /// <param name="folders">The folders of one account.</param>
    /// <returns>The folder, or <see langword="null"/> if the server marks none.</returns>
    public static MailFolder? Automatic(IReadOnlyCollection<MailFolder> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        return folders.FirstOrDefault(f => f.Role == FolderRole.Junk);
    }
}
