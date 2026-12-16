using AwesomeAssertions;
using Swiftlet.Application.Messages;
using Swiftlet.Domain.Folders;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Infrastructure.Tests;

/// <summary>
/// Tests that the message repository tells <see cref="IMessageRemovals"/> about deleted messages.
/// </summary>
public class MessageRemovalReportTests
{
    /// <summary>
    /// Verifies queuing a deletion cancels the watch of that message only.
    /// </summary>
    [Fact]
    public async Task MarkDeletePendingAsync_WatchedMessage_CancelsItsWatch()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var removals = new MessageRemovals();
        var repository = db.CreateMessageRepository(removals);
        var doomed = MailMessage.Create(account.Id, folder.Id, 1, "s", "A", "a@example.com", "r", DateTimeOffset.UnixEpoch, "b");
        var kept = MailMessage.Create(account.Id, folder.Id, 2, "s", "A", "a@example.com", "r", DateTimeOffset.UnixEpoch, "b");
        await repository.AddRangeAsync([doomed, kept], ct);
        using var doomedWatch = removals.Watch(doomed.Id);
        using var keptWatch = removals.Watch(kept.Id);

        await repository.MarkDeletePendingAsync(account.Id, [doomed.Id], ct);

        doomedWatch.Token.IsCancellationRequested.Should().BeTrue();
        keptWatch.Token.IsCancellationRequested.Should().BeFalse();
    }

    /// <summary>
    /// Verifies only a move into Trash counts as a removal.
    /// </summary>
    [Fact]
    public async Task MarkMovePendingAsync_ToTrashOrElsewhere_CancelsOnlyForTrash()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var folders = db.CreateFolderRepository();
        var trash = MailFolder.Create(account.Id, "Trash", "Trash", FolderRole.Trash);
        var archive = MailFolder.Create(account.Id, "Archive", "Archive", FolderRole.Other);
        await folders.AddAsync(trash, ct);
        await folders.AddAsync(archive, ct);
        await folders.SaveChangesAsync(ct);
        var removals = new MessageRemovals();
        var repository = db.CreateMessageRepository(removals);
        var toTrash = MailMessage.Create(account.Id, folder.Id, 1, "s", "A", "a@example.com", "r", DateTimeOffset.UnixEpoch, "b");
        var toArchive = MailMessage.Create(account.Id, folder.Id, 2, "s", "A", "a@example.com", "r", DateTimeOffset.UnixEpoch, "b");
        await repository.AddRangeAsync([toTrash, toArchive], ct);
        using var trashWatch = removals.Watch(toTrash.Id);
        using var archiveWatch = removals.Watch(toArchive.Id);

        await repository.MarkMovePendingAsync(account.Id, [toTrash.Id], trash.Id, ct);
        await repository.MarkMovePendingAsync(account.Id, [toArchive.Id], archive.Id, ct);

        trashWatch.Token.IsCancellationRequested.Should().BeTrue();
        archiveWatch.Token.IsCancellationRequested.Should().BeFalse();
    }
}
