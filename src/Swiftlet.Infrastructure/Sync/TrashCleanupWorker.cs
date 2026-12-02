using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Swiftlet.Application.Abstractions;
using Swiftlet.Application.Logging;
using Swiftlet.Application.Messages;
using Swiftlet.Application.Sync;
using Swiftlet.Domain.Accounts;
using Swiftlet.Domain.Folders;

namespace Swiftlet.Infrastructure.Sync;

/// <summary>
/// Background service that permanently deletes mail that has been in Trash or Junk longer than its account keeps it,
/// shortly after startup and then once a day. Each batch runs under the account's <see cref="SyncCoordinator"/> lock and releases it
/// afterwards. A failure is not repeated at once: the next pass tries again.
/// </summary>
/// <param name="scopeFactory">The service scope factory.</param>
/// <param name="imapFactory">Opens the connection used for an account.</param>
/// <param name="coordinator">Keeps the batches apart from the syncs of the same account.</param>
/// <param name="events">Receives the report of what was deleted.</param>
/// <param name="timeProvider">The clock.</param>
/// <param name="revisions">Reports changed connection settings, which end the work on a connection.</param>
/// <param name="logger">The logger.</param>
public sealed class TrashCleanupWorker(
    IServiceScopeFactory scopeFactory,
    IImapSessionFactory imapFactory,
    SyncCoordinator coordinator,
    SyncEvents events,
    TimeProvider timeProvider,
    AccountConnectionRevisions revisions,
    ILogger<TrashCleanupWorker> logger) : BackgroundService
{
    /// <summary>
    /// How long after startup the first pass begins, so it does not compete with the first load and sync.
    /// </summary>
    internal static readonly TimeSpan InitialDelay = TimeSpan.FromMinutes(2);

    /// <summary>
    /// The time between two passes.
    /// </summary>
    internal static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    /// <summary>
    /// The folder roles cleaned up, in the order they are handled.
    /// </summary>
    private static readonly FolderRole[] CleanedRoles = [FolderRole.Trash, FolderRole.Junk];

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(InitialDelay, timeProvider, stoppingToken);
            while (true)
            {
                try
                {
                    await RunPassAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // A failing database read must not kill the worker; the next pass tries again.
                    logger.LogError(ex, "The Trash and Junk cleanup pass failed.");
                }

                await Task.Delay(Interval, timeProvider, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown requested; what is left has still expired at the next start.
        }
    }

    /// <summary>
    /// Cleans the Trash and Junk folders of every account that asks for it, one after the other.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when all accounts have been handled.</returns>
    internal async Task RunPassAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<MailAccount> accounts;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            accounts = await scope.ServiceProvider.GetRequiredService<IAccountRepository>().GetAllAsync(cancellationToken);
        }

        foreach (var account in accounts.Where(a => a.TrashRetentionDays is not null || a.JunkRetentionDays is not null))
        {
            using var logScope = logger.BeginMailScope(account.EmailAddress);
            await CleanAsync(account.Id, cancellationToken);
        }
    }

    /// <summary>
    /// Deletes everything expired in one account's Trash and Junk folders and reports it; failures end the work on this account only.
    /// </summary>
    /// <param name="accountId">The account identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the account has been handled.</returns>
    private async Task CleanAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var deleted = 0;
        string? refusal = null;
        try
        {
            // Read before the account, so a change in between is noticed.
            var revision = revisions.Get(accountId);
            MailAccount? account;
            await using (var scope = scopeFactory.CreateAsyncScope())
            {
                account = await scope.ServiceProvider.GetRequiredService<IAccountRepository>().GetAsync(accountId, cancellationToken);
            }

            if (account is null)
            {
                return;
            }

            await using var session = await imapFactory.ConnectAsync(account, cancellationToken);
            foreach (var role in CleanedRoles)
            {
                if ((role == FolderRole.Trash ? account.TrashRetentionDays : account.JunkRetentionDays) is null)
                {
                    continue;
                }

                var deletedBefore = deleted;
                try
                {
                    TrashCleanupResult? result;
                    do
                    {
                        result = await RunBatchAsync(session, accountId, revision, role, cancellationToken);

                        // Counted per batch, so a connection lost part way still reports what was deleted.
                        deleted += result?.Deleted ?? 0;
                    }
                    while (result is { Remaining: > 0 });
                }
                catch (Exception ex) when (ex is MailOperationRejectedException or NotSupportedException)
                {
                    // The user chose the cleanup, so they are told that the server does not allow it; the other folder is still handled.
                    logger.LogWarning(ex, "The server refused to clean up {Role}.", role);
                    refusal ??= ex.Message;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    // A failure in one folder (a lost connection, say) must not skip the other one; it is tried again next pass.
                    logger.LogWarning(ex, "Cleaning up {Role} failed; trying again later.", role);
                }
                finally
                {
                    if (deleted > deletedBefore)
                    {
                        logger.LogInformation("Deleted {Count} expired messages from {Role}.", deleted - deletedBefore, role);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // A lost connection or an expired sign-in only postpones the work; the other accounts are still handled.
            logger.LogWarning(ex, "Cleaning up Trash and Junk failed; trying again later.");
        }

        if (deleted > 0 || refusal is not null)
        {
            events.RaiseDeletionProgressed(new DeletionProgressEventArgs(accountId, deleted, 0, true, refusal));
        }
    }

    /// <summary>
    /// Runs one batch under the account's lock, with the settings the account has by then.
    /// </summary>
    /// <param name="session">The IMAP session.</param>
    /// <param name="accountId">The account identifier.</param>
    /// <param name="revision">The connection settings revision the session was opened with.</param>
    /// <param name="role">The role of the folder to clean.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The batch result, or <see langword="null"/> when there is nothing more to do on this connection.</returns>
    private async Task<TrashCleanupResult?> RunBatchAsync(
        IImapSession session,
        Guid accountId,
        int revision,
        FolderRole role,
        CancellationToken cancellationToken)
    {
        return await coordinator.RunExclusiveAsync(
            accountId,
            async () =>
            {
                // Checked under the lock: nothing may be deleted on a server the account no longer uses.
                if (revisions.Get(accountId) != revision)
                {
                    return null;
                }

                await using var scope = scopeFactory.CreateAsyncScope();

                // The account may have been removed or its cleanup switched off meanwhile.
                var account = await scope.ServiceProvider.GetRequiredService<IAccountRepository>().GetAsync(accountId, cancellationToken);
                return account is null
                    ? null
                    : await scope.ServiceProvider.GetRequiredService<TrashCleanupService>()
                        .ProcessBatchAsync(session, account, role, cancellationToken);
            },
            cancellationToken);
    }
}
