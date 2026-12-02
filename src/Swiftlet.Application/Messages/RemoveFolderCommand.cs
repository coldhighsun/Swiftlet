using Mediator;
using Microsoft.Extensions.Logging;
using Swiftlet.Application.Logging;
using Swiftlet.Application.Sync;
using Swiftlet.Domain.Folders;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Application.Messages;

/// <summary>
/// Removes the local copy of a folder the server no longer lists: the folder, its cached messages and their label links.
/// The server is never contacted. The result is <see langword="false"/> when the folder is gone already or is still listed
/// by the server, in which case nothing is removed.
/// </summary>
/// <param name="AccountId">The account that owns the folder.</param>
/// <param name="FolderId">The folder.</param>
public sealed record RemoveFolderCommand(Guid AccountId, Guid FolderId) : ICommand<bool>, IFolderRequest;

/// <summary>
/// Handles <see cref="RemoveFolderCommand"/>.
/// </summary>
/// <param name="folders">The folder repository.</param>
/// <param name="messages">The message repository.</param>
/// <param name="coordinator">Serializes syncs per account.</param>
/// <param name="flags">Keeps the immediate flag push away from the rows while they are removed.</param>
/// <param name="logger">The logger.</param>
public sealed class RemoveFolderCommandHandler(
    IFolderRepository folders,
    IMessageRepository messages,
    SyncCoordinator coordinator,
    FlagCoordinator flags,
    ILogger<RemoveFolderCommandHandler> logger)
    : ICommandHandler<RemoveFolderCommand, bool>
{
    /// <inheritdoc />
    public async ValueTask<bool> Handle(RemoveFolderCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // Under the account lock, so a sync cannot unmark the folder or store messages into it while it is removed.
        return await coordinator.RunExclusiveAsync(
            command.AccountId,
            () => flags.RunExclusiveAsync(command.FolderId, () => RemoveAsync(command, cancellationToken), cancellationToken),
            cancellationToken);
    }

    /// <summary>
    /// Removes the folder if it is still marked as deleted on the server.
    /// </summary>
    /// <param name="command">The command.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns><see langword="true"/> if the folder was removed.</returns>
    private async Task<bool> RemoveAsync(RemoveFolderCommand command, CancellationToken cancellationToken)
    {
        // Read again under the locks: a sync may have found the folder on the server in the meantime.
        var folder = await folders.GetAsync(command.AccountId, command.FolderId, cancellationToken);
        if (folder is not { IsDeletedOnServer: true })
        {
            return false;
        }

        await messages.DeleteByFolderAsync(command.AccountId, folder.Id, cancellationToken);
        await folders.DeleteAsync(command.AccountId, folder.Id, cancellationToken);
        logger.LogInformation("Removed the local copy of folder {Folder}, which the server no longer lists.", folder.FullName);
        return true;
    }
}
