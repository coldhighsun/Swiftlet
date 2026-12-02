using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Swiftlet.Application.Abstractions;
using Swiftlet.Application.Messages;
using Swiftlet.Application.Queries;
using Swiftlet.Application.Sync;
using Swiftlet.Domain.Folders;

namespace Swiftlet.Infrastructure.Tests;

/// <summary>
/// Tests for the folders the server no longer lists: they are marked, left out of every synchronization and removed only on request.
/// </summary>
public class VanishedFolderTests
{
    /// <summary>
    /// The full name of the folder that disappears in the tests.
    /// </summary>
    private const string ImportantName = "[Gmail]/Important";

    /// <summary>
    /// The full name of the folder that keeps the same message.
    /// </summary>
    private const string AllMailName = "[Gmail]/All Mail";

    /// <summary>
    /// Creates the service under test.
    /// </summary>
    /// <param name="db">The test database.</param>
    /// <param name="factory">The IMAP factory.</param>
    /// <returns>The service.</returns>
    private static MailSyncService CreateService(TestDatabase db, FakeImapSessionFactory factory)
    {
        return new MailSyncService(
            db.CreateAccountRepository(),
            db.CreateFolderRepository(),
            db.CreateMessageRepository(),
            factory,
            new FakeSyncSettings(),
            new MailSyncOptions(),
            NullLogger<MailSyncService>.Instance);
    }

    /// <summary>
    /// Creates an account whose server lists Inbox, Important and All Mail, and runs the first sync.
    /// </summary>
    /// <param name="db">The test database.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The service, the fake server and the account identifier.</returns>
    private static async Task<(MailSyncService Service, FakeImapSession Session, Guid AccountId)> SeedAsync(
        TestDatabase db,
        CancellationToken ct)
    {
        var (account, _) = await db.SeedAccountAsync(ct);
        var factory = new FakeImapSessionFactory();
        factory.Session.Folders.Add(TestData.Folder("INBOX", FolderRole.Inbox));
        factory.Session.Folders.Add(TestData.Folder(ImportantName));
        factory.Session.Folders.Add(TestData.Folder(AllMailName, FolderRole.AllMail));
        factory.Session.Messages["INBOX"] = [TestData.Remote(1)];
        factory.Session.Messages[ImportantName] = [TestData.Remote(7, messageId: "<shared@example.com>")];
        factory.Session.Messages[AllMailName] = [TestData.Remote(9, messageId: "<shared@example.com>")];
        var service = CreateService(db, factory);
        await service.SyncAsync(account.Id, ct);
        return (service, factory.Session, account.Id);
    }

    /// <summary>
    /// Reads one cached folder through a fresh repository.
    /// </summary>
    /// <param name="db">The test database.</param>
    /// <param name="accountId">The account identifier.</param>
    /// <param name="fullName">The folder's full name.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The folder.</returns>
    private static async Task<MailFolder> FolderAsync(TestDatabase db, Guid accountId, string fullName, CancellationToken ct)
    {
        await using var verifier = db.CreateVerifier();
        return (await verifier.Folders().GetByAccountAsync(accountId, ct)).Single(f => f.FullName == fullName);
    }

    /// <summary>
    /// Counts the visible cached messages of a folder.
    /// </summary>
    /// <param name="db">The test database.</param>
    /// <param name="accountId">The account identifier.</param>
    /// <param name="folderId">The folder identifier.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The number of messages.</returns>
    private static async Task<int> CountAsync(TestDatabase db, Guid accountId, Guid folderId, CancellationToken ct)
    {
        await using var verifier = db.CreateVerifier();
        return (await verifier.Messages().GetByFolderAsync(accountId, folderId, 0, 100, ct)).Count;
    }

    /// <summary>
    /// Removes Important from the fake server's list and synchronizes the account.
    /// </summary>
    /// <param name="service">The service.</param>
    /// <param name="session">The fake server.</param>
    /// <param name="accountId">The account identifier.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that completes when the sync is done.</returns>
    private static async Task HideImportantAndSyncAsync(MailSyncService service, FakeImapSession session, Guid accountId, CancellationToken ct)
    {
        session.Folders.RemoveAll(f => f.FullName == ImportantName);
        await service.SyncAsync(accountId, ct);
    }

    /// <summary>
    /// Verifies a folder missing from the server's list is marked, and nothing is deleted.
    /// </summary>
    [Fact]
    public async Task SyncAsync_FolderMissingFromServer_MarksFolderAndKeepsMessages()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (service, session, accountId) = await SeedAsync(db, ct);

        await HideImportantAndSyncAsync(service, session, accountId, ct);

        var important = await FolderAsync(db, accountId, ImportantName, ct);
        important.IsDeletedOnServer.Should().BeTrue();
        (await FolderAsync(db, accountId, AllMailName, ct)).IsDeletedOnServer.Should().BeFalse();
        (await CountAsync(db, accountId, important.Id, ct)).Should().Be(1);
    }

    /// <summary>
    /// Verifies a marked folder is no longer synchronized.
    /// </summary>
    [Fact]
    public async Task SyncAsync_MarkedFolder_IsNotSynchronized()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (service, session, accountId) = await SeedAsync(db, ct);
        await HideImportantAndSyncAsync(service, session, accountId, ct);
        session.FetchCalls.Clear();
        session.Messages[ImportantName].Add(TestData.Remote(8));

        await service.SyncAsync(accountId, ct);

        session.FetchCalls.Should().NotContain(c => c.Folder == ImportantName);
        var important = await FolderAsync(db, accountId, ImportantName, ct);
        (await CountAsync(db, accountId, important.Id, ct)).Should().Be(1);
    }

    /// <summary>
    /// Verifies a marked folder the server lists again is unmarked and synchronized again.
    /// </summary>
    [Fact]
    public async Task SyncAsync_MarkedFolderListedAgain_ClearsMarkAndSynchronizes()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (service, session, accountId) = await SeedAsync(db, ct);
        await HideImportantAndSyncAsync(service, session, accountId, ct);
        session.Folders.Add(TestData.Folder(ImportantName));
        session.Messages[ImportantName].Add(TestData.Remote(8));

        await service.SyncAsync(accountId, ct);

        var important = await FolderAsync(db, accountId, ImportantName, ct);
        important.IsDeletedOnServer.Should().BeFalse();
        (await CountAsync(db, accountId, important.Id, ct)).Should().Be(2);
    }

    /// <summary>
    /// Verifies a folder that is still listed, but cannot be selected, is not marked.
    /// </summary>
    [Fact]
    public async Task SyncAsync_FolderListedAsNoselect_IsNotMarked()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (service, session, accountId) = await SeedAsync(db, ct);
        var index = session.Folders.FindIndex(f => f.FullName == ImportantName);
        session.Folders[index] = session.Folders[index] with { CanSelect = false };

        await service.SyncAsync(accountId, ct);

        (await FolderAsync(db, accountId, ImportantName, ct)).IsDeletedOnServer.Should().BeFalse();
    }

    /// <summary>
    /// Verifies an empty list changes no mark, so an odd answer does no harm.
    /// </summary>
    [Fact]
    public async Task SyncAsync_EmptyFolderList_ChangesNoMarks()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (service, session, accountId) = await SeedAsync(db, ct);
        session.Folders.Clear();

        await service.SyncAsync(accountId, ct);

        (await FolderAsync(db, accountId, ImportantName, ct)).IsDeletedOnServer.Should().BeFalse();
        (await FolderAsync(db, accountId, AllMailName, ct)).IsDeletedOnServer.Should().BeFalse();
    }

    /// <summary>
    /// Verifies a list holding only the inbox marks the other folders without deleting any message, and a full list undoes it.
    /// </summary>
    [Fact]
    public async Task SyncAsync_ListWithOnlyInbox_MarksOthersButKeepsAllData()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (service, session, accountId) = await SeedAsync(db, ct);
        var full = session.Folders.ToList();
        session.Folders.RemoveAll(f => f.FullName != "INBOX");

        await service.SyncAsync(accountId, ct);

        var allMail = await FolderAsync(db, accountId, AllMailName, ct);
        allMail.IsDeletedOnServer.Should().BeTrue();
        (await CountAsync(db, accountId, allMail.Id, ct)).Should().Be(1);

        session.Folders.Clear();
        session.Folders.AddRange(full);
        await service.SyncAsync(accountId, ct);

        (await FolderAsync(db, accountId, AllMailName, ct)).IsDeletedOnServer.Should().BeFalse();
    }

    /// <summary>
    /// Verifies messages waiting to be deleted in a folder that disappears are shown again.
    /// </summary>
    [Fact]
    public async Task SyncAsync_FolderMissingFromServer_ShowsMessagesWaitingForDeletionAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (service, session, accountId) = await SeedAsync(db, ct);
        var important = await FolderAsync(db, accountId, ImportantName, ct);
        await using (var verifier = db.CreateVerifier())
        {
            var cached = await verifier.Messages().GetByFolderAsync(accountId, important.Id, 0, 10, ct);
            await verifier.Messages().MarkDeletePendingAsync(accountId, [cached.Single().Id], ct);
        }

        (await CountAsync(db, accountId, important.Id, ct)).Should().Be(0);

        await HideImportantAndSyncAsync(service, session, accountId, ct);

        (await CountAsync(db, accountId, important.Id, ct)).Should().Be(1);
    }

    /// <summary>
    /// Verifies the check done when a folder is opened leaves a marked folder alone.
    /// </summary>
    [Fact]
    public async Task SyncSingleFolderAsync_MarkedFolder_ReturnsNoChangeAndDoesNotFetch()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (service, session, accountId) = await SeedAsync(db, ct);
        await HideImportantAndSyncAsync(service, session, accountId, ct);
        var important = await FolderAsync(db, accountId, ImportantName, ct);
        session.FetchCalls.Clear();
        session.Messages[ImportantName].Add(TestData.Remote(8));

        var result = await service.SyncSingleFolderAsync(accountId, important.Id, ct);

        result.Should().Be(new FolderSyncResult(0, false));
        session.FetchCalls.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies the backfill leaves a marked folder out.
    /// </summary>
    [Fact]
    public async Task GetFoldersToBackfillAsync_MarkedFolder_IsLeftOut()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (service, session, accountId) = await SeedAsync(db, ct);
        await HideImportantAndSyncAsync(service, session, accountId, ct);
        var backfill = new MailBackfillService(
            db.CreateFolderRepository(),
            db.CreateMessageRepository(),
            new MailSyncOptions(),
            NullLogger<MailBackfillService>.Instance);

        var folders = await backfill.GetFoldersToBackfillAsync(accountId, ct);

        folders.Select(f => f.FullName).Should().BeEquivalentTo(["INBOX", AllMailName]);
    }

    /// <summary>
    /// Verifies a read change made in a marked folder stays local: nothing of it is waiting to be pushed.
    /// </summary>
    [Fact]
    public async Task GetPendingFoldersAsync_MarkedFolderWithPendingFlags_IsLeftOut()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (service, session, accountId) = await SeedAsync(db, ct);
        await HideImportantAndSyncAsync(service, session, accountId, ct);
        var important = await FolderAsync(db, accountId, ImportantName, ct);
        await using (var verifier = db.CreateVerifier())
        {
            var context = await verifier.AccountAsync(accountId, ct);
            var message = await context.Messages.SingleAsync(m => m.FolderId == important.Id, ct);
            message.SetRead(true);
            message.SetFlagged(true);
            await context.SaveChangesAsync(ct);
        }

        var pending = new PendingFlagService(
            db.CreateFolderRepository(),
            db.CreateMessageRepository(),
            new FlagCoordinator(),
            NullLogger<PendingFlagService>.Instance);

        (await pending.GetPendingFoldersAsync(accountId, ct)).Should().NotContain(important.Id);
    }

    /// <summary>
    /// Verifies moving messages into a marked folder is refused.
    /// </summary>
    [Fact]
    public async Task Handle_MoveToMarkedFolder_Throws()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (service, session, accountId) = await SeedAsync(db, ct);
        await HideImportantAndSyncAsync(service, session, accountId, ct);
        var important = await FolderAsync(db, accountId, ImportantName, ct);
        var inbox = await FolderAsync(db, accountId, "INBOX", ct);
        var cached = await db.CreateMessageRepository().GetByFolderAsync(accountId, inbox.Id, 0, 10, ct);
        var handler = new MoveMessagesCommandHandler(db.CreateFolderRepository(), db.CreateMessageRepository(), new DeletionSignal());

        var act = async () => await handler.Handle(new MoveMessagesCommand(accountId, [cached[0].Id], important.Id), ct);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    /// <summary>
    /// Verifies a backfill batch that was already planned leaves a folder alone when it was marked meanwhile.
    /// </summary>
    [Fact]
    public async Task BackfillBatchAsync_FolderMarkedMeanwhile_SkipsWithoutAskingServer()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (service, session, accountId) = await SeedAsync(db, ct);
        await HideImportantAndSyncAsync(service, session, accountId, ct);
        var important = await FolderAsync(db, accountId, ImportantName, ct);
        var backfill = new MailBackfillService(
            db.CreateFolderRepository(),
            db.CreateMessageRepository(),
            new MailSyncOptions(),
            NullLogger<MailBackfillService>.Instance);

        var result = await backfill.BackfillBatchAsync(session, accountId, important.Id, ct);

        result.Outcome.Should().Be(BackfillOutcome.Skipped);
    }

    /// <summary>
    /// Creates a message with an embedded image and an attachment in the Important folder, then lets the folder disappear.
    /// </summary>
    /// <param name="db">The test database.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The identifiers of the account, the message and its attachment, and the connection factory the handlers use.</returns>
    private static async Task<(Guid AccountId, Guid MessageId, Guid AttachmentId, FakeImapSessionFactory Factory)> SeedRichMessageInMarkedFolderAsync(
        TestDatabase db,
        CancellationToken ct)
    {
        var (service, session, accountId) = await SeedAsync(db, ct);
        session.Messages[ImportantName].Add(TestData.Remote(8) with
        {
            BodyHtml = "<img src=\"cid:logo@example.com\">",
            Attachments = [new RemoteAttachment("report.txt", "text/plain", 12)],
        });
        await service.SyncAsync(accountId, ct);
        await HideImportantAndSyncAsync(service, session, accountId, ct);
        var important = await FolderAsync(db, accountId, ImportantName, ct);
        var cached = await db.CreateMessageRepository().GetByFolderAsync(accountId, important.Id, 0, 10, ct);
        var message = await db.CreateMessageRepository().GetAsync(accountId, cached.Single(m => m.Uid == 8).Id, ct);
        return (accountId, message!.Id, message.Attachments.Single().Id, new FakeImapSessionFactory());
    }

    /// <summary>
    /// Verifies embedded images of a message in a marked folder are skipped without connecting to the server.
    /// </summary>
    [Fact]
    public async Task Handle_InlineImagesOfMessageInMarkedFolder_ReturnsNothingWithoutConnecting()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (accountId, messageId, _, factory) = await SeedRichMessageInMarkedFolderAsync(db, ct);
        var handler = new GetInlineImagesQueryHandler(
            db.CreateMessageRepository(), db.CreateFolderRepository(), db.CreateAccountRepository(), factory);

        var images = await handler.Handle(new GetInlineImagesQuery(accountId, messageId), ct);

        images.Should().BeEmpty();
        factory.ConnectCount.Should().Be(0);
    }

    /// <summary>
    /// Verifies downloading an attachment of a message in a marked folder fails without connecting to the server.
    /// </summary>
    [Fact]
    public async Task Handle_DownloadAttachmentInMarkedFolder_ThrowsWithoutConnecting()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (accountId, messageId, attachmentId, factory) = await SeedRichMessageInMarkedFolderAsync(db, ct);
        var handler = new DownloadAttachmentQueryHandler(
            db.CreateMessageRepository(), db.CreateFolderRepository(), db.CreateAccountRepository(), factory);

        var act = async () => await handler.Handle(new DownloadAttachmentQuery(accountId, messageId, attachmentId), ct);

        await act.Should().ThrowAsync<InvalidOperationException>();
        factory.ConnectCount.Should().Be(0);
    }

    /// <summary>
    /// Verifies a request to delete everything in a marked folder is ignored.
    /// </summary>
    [Fact]
    public async Task Handle_EmptyMarkedFolder_ReturnsFalse()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (service, session, accountId) = await SeedAsync(db, ct);
        await HideImportantAndSyncAsync(service, session, accountId, ct);
        var important = await FolderAsync(db, accountId, ImportantName, ct);
        var handler = new EmptyFolderCommandHandler(db.CreateFolderRepository(), db.CreateMessageRepository(), new DeletionSignal());

        var queued = await handler.Handle(new EmptyFolderCommand(accountId, important.Id), ct);

        queued.Should().BeFalse();
        (await CountAsync(db, accountId, important.Id, ct)).Should().Be(1);
    }

    /// <summary>
    /// Creates the handler that removes a folder.
    /// </summary>
    /// <param name="db">The test database.</param>
    /// <returns>The handler.</returns>
    private static RemoveFolderCommandHandler CreateRemoveHandler(TestDatabase db)
    {
        return new RemoveFolderCommandHandler(
            db.CreateFolderRepository(),
            db.CreateMessageRepository(),
            new SyncCoordinator(),
            new FlagCoordinator(),
            NullLogger<RemoveFolderCommandHandler>.Instance);
    }

    /// <summary>
    /// Verifies removing a marked folder deletes its row and messages, and nothing else.
    /// </summary>
    [Fact]
    public async Task Handle_RemoveMarkedFolder_RemovesFolderAndMessagesOnly()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (service, session, accountId) = await SeedAsync(db, ct);
        await HideImportantAndSyncAsync(service, session, accountId, ct);
        var important = await FolderAsync(db, accountId, ImportantName, ct);

        var removed = await CreateRemoveHandler(db).Handle(new RemoveFolderCommand(accountId, important.Id), ct);

        removed.Should().BeTrue();
        await using var verifier = db.CreateVerifier();
        var names = (await verifier.Folders().GetByAccountAsync(accountId, ct)).Select(f => f.FullName);
        names.Should().BeEquivalentTo(["INBOX", AllMailName]);
        var allMail = await FolderAsync(db, accountId, AllMailName, ct);
        (await CountAsync(db, accountId, allMail.Id, ct)).Should().Be(1);
        (await CountAsync(db, accountId, important.Id, ct)).Should().Be(0);
    }

    /// <summary>
    /// Verifies a folder the server still lists is never removed.
    /// </summary>
    [Fact]
    public async Task Handle_RemoveUnmarkedFolder_ReturnsFalseAndKeepsFolder()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (_, _, accountId) = await SeedAsync(db, ct);
        var important = await FolderAsync(db, accountId, ImportantName, ct);

        var removed = await CreateRemoveHandler(db).Handle(new RemoveFolderCommand(accountId, important.Id), ct);

        removed.Should().BeFalse();
        (await CountAsync(db, accountId, important.Id, ct)).Should().Be(1);
    }

    /// <summary>
    /// Verifies the repository removes only the requested folder row, and a second call changes nothing.
    /// </summary>
    [Fact]
    public async Task DeleteAsync_ExistingFolder_RemovesOnlyThatFolderRow()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (_, _, accountId) = await SeedAsync(db, ct);
        var repository = db.CreateFolderRepository();
        var important = (await repository.GetByAccountAsync(accountId, ct)).Single(f => f.FullName == ImportantName);

        await repository.DeleteAsync(accountId, important.Id, ct);
        await repository.DeleteAsync(accountId, important.Id, ct);

        await using var verifier = db.CreateVerifier();
        var names = (await verifier.Folders().GetByAccountAsync(accountId, ct)).Select(f => f.FullName);
        names.Should().BeEquivalentTo(["INBOX", AllMailName]);
    }
}
