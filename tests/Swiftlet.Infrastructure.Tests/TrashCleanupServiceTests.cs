using AwesomeAssertions;
using Swiftlet.Application.Abstractions;
using Swiftlet.Application.Messages;
using Swiftlet.Domain.Accounts;
using Swiftlet.Domain.Folders;
using Swiftlet.Domain.Messages;
using Swiftlet.Infrastructure.Persistence.Repositories;

namespace Swiftlet.Infrastructure.Tests;

/// <summary>
/// Tests for the automatic cleanup of the Trash folder.
/// </summary>
public sealed class TrashCleanupServiceTests
{
    [Fact]
    public async Task ProcessBatch_FirstLook_DeletesNothingAndStoresTheCheckpoint()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        await using var s = await Scenario.CreateAsync(ct);
        await s.PutAsync(10, ct);

        // Act
        var result = await s.ProcessAsync(ct);

        // Assert
        result.Should().BeNull();
        s.Server.DeleteCalls.Should().BeEmpty();
        await using var verifier = s.Db.CreateVerifier();
        var folders = await verifier.Folders().GetByAccountAsync(s.Account.Id, ct);
        folders.Single(f => f.Role == FolderRole.Trash).TrashCheckpoints
            .Should().Equal(new UidCheckpoint(10, s.Clock.Now));
    }

    [Fact]
    public async Task ProcessBatch_RetentionPassed_DeletesExpiredMessagesPermanently()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        await using var s = await Scenario.CreateAsync(ct);
        var old = await s.PutAsync(10, ct);

        // A message the server holds but that was never downloaded.
        s.Server.Messages["Trash"].Add(TestData.Remote(4));
        await s.ProcessAsync(ct);
        s.Clock.Now = s.Clock.Now.AddDays(7);
        var fresh = await s.PutAsync(11, ct);

        // Act
        var result = await s.ProcessAsync(ct);

        // Assert
        result.Should().Be(new TrashCleanupResult("Trash", 2, 0));
        var call = s.Server.DeleteCalls.Should().ContainSingle().Which;
        call.Folder.Should().Be("Trash");
        call.Uids.Should().Equal(4u, 10u);
        call.Destination.Should().BeNull();
        (await s.FindAsync(old.Id, ct)).Should().BeNull();
        (await s.FindAsync(fresh.Id, ct)).Should().NotBeNull();
    }

    [Fact]
    public async Task ProcessBatch_BeforeTheRetention_DeletesNothing()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        await using var s = await Scenario.CreateAsync(ct);
        await s.PutAsync(10, ct);
        await s.ProcessAsync(ct);
        s.Clock.Now = s.Clock.Now.AddDays(6);

        // Act
        var result = await s.ProcessAsync(ct);

        // Assert
        result.Should().BeNull();
        s.Server.DeleteCalls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProcessBatch_MessageAwaitingDeletionOrMove_IsLeftAlone(bool move)
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        await using var s = await Scenario.CreateAsync(ct);
        var leaving = await s.PutAsync(10, ct);
        await s.PutAsync(11, ct);
        await s.ProcessAsync(ct);
        s.Clock.Now = s.Clock.Now.AddDays(7);
        if (move)
        {
            await s.Messages.MarkMovePendingAsync(s.Account.Id, [leaving.Id], s.Inbox.Id, ct);
        }
        else
        {
            await s.Messages.MarkDeletePendingAsync(s.Account.Id, [leaving.Id], ct);
        }

        // Act
        await s.ProcessAsync(ct);

        // Assert
        s.Server.DeleteCalls.Should().ContainSingle().Which.Uids.Should().Equal(11u);
        (await s.FindAsync(leaving.Id, ct)).Should().NotBeNull();
    }

    [Fact]
    public async Task ProcessBatch_ManyExpired_WorksInBatches()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        await using var s = await Scenario.CreateAsync(ct);
        s.Server.Messages["Trash"] = [.. Enumerable.Range(1, 150).Select(i => TestData.Remote((uint)i))];
        await s.ProcessAsync(ct);
        s.Clock.Now = s.Clock.Now.AddDays(7);

        // Act
        var first = await s.ProcessAsync(ct);
        var second = await s.ProcessAsync(ct);
        var third = await s.ProcessAsync(ct);

        // Assert
        first.Should().Be(new TrashCleanupResult("Trash", 100, 50));
        second.Should().Be(new TrashCleanupResult("Trash", 50, 0));
        third.Should().BeNull();
    }

    [Fact]
    public async Task ProcessBatch_ServerFails_KeepsTheCacheAndTriesAgain()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        await using var s = await Scenario.CreateAsync(ct);
        var message = await s.PutAsync(10, ct);
        await s.ProcessAsync(ct);
        s.Clock.Now = s.Clock.Now.AddDays(7);
        s.Server.DeleteFailures.Enqueue(new IOException("connection lost"));

        // Act
        var failed = () => s.ProcessAsync(ct);
        await failed.Should().ThrowAsync<IOException>();
        var kept = await s.FindAsync(message.Id, ct);
        var retried = await s.ProcessAsync(ct);

        // Assert
        kept.Should().NotBeNull();
        retried!.Deleted.Should().Be(1);
    }

    [Fact]
    public async Task ProcessBatch_UidValidityChangedOnServer_DoesNothing()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        await using var s = await Scenario.CreateAsync(ct);
        await s.PutAsync(10, ct);
        await s.ProcessAsync(ct);
        s.Clock.Now = s.Clock.Now.AddDays(7);
        s.Server.UidValidity["Trash"] = 2;

        // Act
        var result = await s.ProcessAsync(ct);

        // Assert
        result.Should().BeNull();
        s.Server.DeleteCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessBatch_TrashNeverSynchronized_DoesNothing()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        await using var s = await Scenario.CreateAsync(ct, synchronized: false);
        s.Server.Messages["Trash"] = [TestData.Remote(10)];

        // Act
        var result = await s.ProcessAsync(ct);

        // Assert
        result.Should().BeNull();
        s.Server.RangeCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessBatch_NoTrashFolder_DoesNothing()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        await using var s = await Scenario.CreateAsync(ct, withTrash: false);

        // Act
        var result = await s.ProcessAsync(ct);

        // Assert
        result.Should().BeNull();
        s.Server.RangeCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessBatch_CleanupOff_DoesNothing()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        await using var s = await Scenario.CreateAsync(ct);
        s.Account.ChangeTrashRetention(null, s.Clock.Now);
        await s.PutAsync(10, ct);

        // Act
        var result = await s.ProcessAsync(ct);

        // Assert
        result.Should().BeNull();
        s.Server.RangeCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessBatch_JunkFirstLook_DeletesNothingAndStoresTheJunkCheckpoint()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        await using var s = await Scenario.CreateAsync(ct);
        await s.AddJunkAsync(ct);
        await s.PutJunkAsync(10, ct);

        // Act
        var result = await s.ProcessJunkAsync(ct);

        // Assert
        result.Should().BeNull();
        s.Server.DeleteCalls.Should().BeEmpty();
        await using var verifier = s.Db.CreateVerifier();
        var folders = await verifier.Folders().GetByAccountAsync(s.Account.Id, ct);
        var junk = folders.Single(f => f.Role == FolderRole.Junk);
        junk.JunkCheckpoints.Should().Equal(new UidCheckpoint(10, s.Clock.Now));
        junk.TrashCheckpoints.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessBatch_JunkRetentionPassed_DeletesExpiredMessagesPermanently()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        await using var s = await Scenario.CreateAsync(ct);
        await s.AddJunkAsync(ct);
        var old = await s.PutJunkAsync(10, ct);
        await s.ProcessJunkAsync(ct);
        s.Clock.Now = s.Clock.Now.AddDays(7);
        var fresh = await s.PutJunkAsync(11, ct);

        // Act
        var result = await s.ProcessJunkAsync(ct);

        // Assert
        result.Should().Be(new TrashCleanupResult("Junk", 1, 0));
        var call = s.Server.DeleteCalls.Should().ContainSingle().Which;
        call.Folder.Should().Be("Junk");
        call.Uids.Should().Equal(10u);
        call.Destination.Should().BeNull();
        (await s.FindAsync(old.Id, ct)).Should().BeNull();
        (await s.FindAsync(fresh.Id, ct)).Should().NotBeNull();
    }

    [Fact]
    public async Task ProcessBatch_ChosenJunkFolder_CleansThatFolderEvenWithoutTheJunkRole()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        await using var s = await Scenario.CreateAsync(ct);
        await s.AddJunkAsync(ct, "Bulk", FolderRole.Other);
        s.Account.ChangeJunkFolder("Bulk");
        var old = await s.PutJunkAsync(10, ct);
        await s.ProcessJunkAsync(ct);
        s.Clock.Now = s.Clock.Now.AddDays(7);

        // Act
        var result = await s.ProcessJunkAsync(ct);

        // Assert
        result.Should().Be(new TrashCleanupResult("Bulk", 1, 0));
        s.Server.DeleteCalls.Should().ContainSingle().Which.Folder.Should().Be("Bulk");
        (await s.FindAsync(old.Id, ct)).Should().BeNull();
    }

    [Fact]
    public async Task ProcessBatch_ChosenJunkFolderMissing_DoesNotTouchTheJunkRoleFolder()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        await using var s = await Scenario.CreateAsync(ct);
        await s.AddJunkAsync(ct);
        s.Account.ChangeJunkFolder("Gone");
        await s.PutJunkAsync(10, ct);

        // Act
        var result = await s.ProcessJunkAsync(ct);

        // Assert
        result.Should().BeNull();
        s.Server.RangeCalls.Should().BeEmpty();
        s.Server.DeleteCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessBatch_ChosenJunkFolderIsTheInbox_DeletesNothing()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        await using var s = await Scenario.CreateAsync(ct);
        await s.AddJunkAsync(ct, "Mail", FolderRole.Inbox);
        s.Account.ChangeJunkFolder("Mail");
        await s.PutJunkAsync(10, ct);
        s.Clock.Now = s.Clock.Now.AddDays(30);

        // Act
        var result = await s.ProcessJunkAsync(ct);

        // Assert
        result.Should().BeNull();
        s.Server.DeleteCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessBatch_JunkCleanupOff_DoesNothing()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        await using var s = await Scenario.CreateAsync(ct);
        await s.AddJunkAsync(ct);
        s.Account.ChangeJunkRetention(null, s.Clock.Now);
        await s.PutJunkAsync(10, ct);

        // Act
        var result = await s.ProcessJunkAsync(ct);

        // Assert
        result.Should().BeNull();
        s.Server.RangeCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessBatch_NoJunkFolder_DoesNothing()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        await using var s = await Scenario.CreateAsync(ct);
        s.Account.ChangeJunkRetention(7, s.Clock.Now);

        // Act
        var result = await s.ProcessJunkAsync(ct);

        // Assert
        result.Should().BeNull();
        s.Server.RangeCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessBatch_OtherRole_Throws()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        await using var s = await Scenario.CreateAsync(ct);

        // Act
        var act = () => s.Service.ProcessBatchAsync(s.Server, s.Account, FolderRole.Inbox, ct);

        // Assert
        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    /// <summary>
    /// An account that keeps deleted mail for a week, with its repositories and a scripted server.
    /// </summary>
    private sealed class Scenario : IAsyncDisposable
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="Scenario"/> class.
        /// </summary>
        /// <param name="db">The database.</param>
        /// <param name="account">The account.</param>
        /// <param name="inbox">The INBOX.</param>
        private Scenario(TestDatabase db, MailAccount account, MailFolder inbox)
        {
            Db = db;
            Account = account;
            Inbox = inbox;
            Messages = db.CreateMessageRepository();
            Folders = db.CreateFolderRepository();
            Service = new TrashCleanupService(Folders, Messages, Clock);
        }

        /// <summary>
        /// Gets the database.
        /// </summary>
        public TestDatabase Db { get; }

        /// <summary>
        /// Gets the account.
        /// </summary>
        public MailAccount Account { get; }

        /// <summary>
        /// Gets the INBOX.
        /// </summary>
        public MailFolder Inbox { get; }

        /// <summary>
        /// Gets the Trash, if the scenario has one.
        /// </summary>
        public MailFolder? Trash { get; private set; }

        /// <summary>
        /// Gets the Junk folder, if the scenario has one.
        /// </summary>
        public MailFolder? Junk { get; private set; }

        /// <summary>
        /// Gets the message repository.
        /// </summary>
        public MessageRepository Messages { get; }

        /// <summary>
        /// Gets the folder repository.
        /// </summary>
        public FolderRepository Folders { get; }

        /// <summary>
        /// Gets the clock.
        /// </summary>
        public ManualTimeProvider Clock { get; } = new();

        /// <summary>
        /// Gets the service under test.
        /// </summary>
        public TrashCleanupService Service { get; }

        /// <summary>
        /// Gets the scripted server.
        /// </summary>
        public FakeImapSession Server { get; } = new();

        /// <summary>
        /// Creates a scenario.
        /// </summary>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <param name="withTrash">Whether the account has a Trash.</param>
        /// <param name="synchronized">Whether the Trash was synchronized before.</param>
        /// <returns>The scenario.</returns>
        public static async Task<Scenario> CreateAsync(
            CancellationToken cancellationToken,
            bool withTrash = true,
            bool synchronized = true)
        {
            var db = await TestDatabase.CreateAsync(cancellationToken);
            var (account, inbox) = await db.SeedAccountAsync(cancellationToken);
            var scenario = new Scenario(db, account, inbox);
            account.ChangeTrashRetention(7, scenario.Clock.Now);
            if (withTrash)
            {
                var trash = MailFolder.Create(account.Id, "Trash", "Trash", FolderRole.Trash);
                if (synchronized)
                {
                    trash.UpdateUidValidity(1);
                }

                await scenario.Folders.AddAsync(trash, cancellationToken);
                await scenario.Folders.SaveChangesAsync(cancellationToken);
                scenario.Trash = trash;
            }

            return scenario;
        }

        /// <summary>
        /// Puts a message into the Trash on the server and in the cache.
        /// </summary>
        /// <param name="uid">The UID.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The cached message.</returns>
        public async Task<MailMessage> PutAsync(uint uid, CancellationToken cancellationToken)
        {
            var message = MailMessage.Create(
                Account.Id, Trash!.Id, uid, "s", "A", "a@example.com", "r", DateTimeOffset.UnixEpoch.AddMinutes(uid), "b", null, null);
            await Messages.AddAsync(message, cancellationToken);
            if (!Server.Messages.TryGetValue("Trash", out var list))
            {
                list = [];
                Server.Messages["Trash"] = list;
            }

            list.Add(TestData.Remote(uid));
            return message;
        }

        /// <summary>
        /// Runs one cleanup batch.
        /// </summary>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The result.</returns>
        public Task<TrashCleanupResult?> ProcessAsync(CancellationToken cancellationToken)
        {
            return Service.ProcessBatchAsync(Server, Account, FolderRole.Trash, cancellationToken);
        }

        /// <summary>
        /// Runs one cleanup batch on the Junk folder.
        /// </summary>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The result.</returns>
        public Task<TrashCleanupResult?> ProcessJunkAsync(CancellationToken cancellationToken)
        {
            return Service.ProcessBatchAsync(Server, Account, FolderRole.Junk, cancellationToken);
        }

        /// <summary>
        /// Adds a synchronized Junk folder and switches its cleanup on.
        /// </summary>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <param name="name">The full name of the folder.</param>
        /// <param name="role">The role of the folder.</param>
        /// <returns>A task that completes when the folder is stored.</returns>
        public async Task AddJunkAsync(CancellationToken cancellationToken, string name = "Junk", FolderRole role = FolderRole.Junk)
        {
            // Switching off and on makes the cleanup count from the test clock.
            Account.ChangeJunkRetention(null, Clock.Now);
            Account.ChangeJunkRetention(7, Clock.Now);
            var junk = MailFolder.Create(Account.Id, name, name, role);
            junk.UpdateUidValidity(1);
            await Folders.AddAsync(junk, cancellationToken);
            await Folders.SaveChangesAsync(cancellationToken);
            Junk = junk;
        }

        /// <summary>
        /// Puts a message into the Junk folder on the server and in the cache.
        /// </summary>
        /// <param name="uid">The UID.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The cached message.</returns>
        public async Task<MailMessage> PutJunkAsync(uint uid, CancellationToken cancellationToken)
        {
            var message = MailMessage.Create(
                Account.Id, Junk!.Id, uid, "s", "A", "a@example.com", "r", DateTimeOffset.UnixEpoch.AddMinutes(uid), "b", null, null);
            await Messages.AddAsync(message, cancellationToken);
            if (!Server.Messages.TryGetValue(Junk.FullName, out var list))
            {
                list = [];
                Server.Messages[Junk.FullName] = list;
            }

            list.Add(TestData.Remote(uid));
            return message;
        }

        /// <summary>
        /// Looks a message up with fresh contexts.
        /// </summary>
        /// <param name="id">The message identifier.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The stored message, if any.</returns>
        public async Task<MailMessage?> FindAsync(Guid id, CancellationToken cancellationToken)
        {
            await using var verifier = Db.CreateVerifier();
            return await verifier.Messages().GetAsync(Account.Id, id, cancellationToken);
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            return Db.DisposeAsync();
        }
    }
}
