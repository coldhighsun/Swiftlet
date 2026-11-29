using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Swiftlet.Application.Sync;
using Swiftlet.Domain.Folders;
using Swiftlet.Domain.Messages;
using Swiftlet.Infrastructure.Persistence.Repositories;

namespace Swiftlet.Infrastructure.Tests;

/// <summary>
/// Tests for the CONDSTORE based flag pull of <see cref="MailSyncService"/>: only changes are read between full pulls.
/// </summary>
public sealed class IncrementalFlagPullTests
{
    /// <summary>
    /// A clock the tests move by hand.
    /// </summary>
    private sealed class ManualClock : TimeProvider
    {
        /// <summary>
        /// Gets or sets the current time.
        /// </summary>
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);

        /// <inheritdoc />
        public override DateTimeOffset GetUtcNow()
        {
            return Now;
        }
    }

    /// <summary>
    /// The objects of one scenario.
    /// </summary>
    /// <param name="Service">The service under test.</param>
    /// <param name="Session">The scripted server.</param>
    /// <param name="Clock">The clock the service reads.</param>
    /// <param name="AccountId">The account.</param>
    /// <param name="FolderId">The INBOX.</param>
    private sealed record Scenario(MailSyncService Service, FakeImapSession Session, ManualClock Clock, Guid AccountId, Guid FolderId);

    /// <summary>
    /// Creates an account whose INBOX holds the given UIDs on a CONDSTORE server and runs the first sync.
    /// </summary>
    /// <param name="db">The test database.</param>
    /// <param name="supportsModSeq">Whether the server supports CONDSTORE.</param>
    /// <param name="uids">The server UIDs.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The scenario.</returns>
    /// <param name="configure">Prepares the server before the first sync; optional.</param>
    private static async Task<Scenario> SeedAsync(
        TestDatabase db,
        bool supportsModSeq,
        uint[] uids,
        CancellationToken ct,
        Action<FakeImapSession>? configure = null)
    {
        var (account, _) = await db.SeedAccountAsync(ct);
        var factory = new FakeImapSessionFactory();
        factory.Session.SupportsModSeq = supportsModSeq;
        factory.Session.Folders.Add(TestData.Folder("INBOX", FolderRole.Inbox));
        factory.Session.Messages["INBOX"] = [.. uids.Select(u => TestData.Remote(u))];
        configure?.Invoke(factory.Session);
        var clock = new ManualClock();
        var service = new MailSyncService(
            db.CreateAccountRepository(),
            db.CreateFolderRepository(),
            db.CreateMessageRepository(),
            factory,
            new FakeSyncSettings { RemoveServerDeletedMessages = true },
            new MailSyncOptions(),
            NullLogger<MailSyncService>.Instance,
            timeProvider: clock);
        await service.SyncAsync(account.Id, ct);
        var inbox = (await db.CreateFolderRepository().GetByAccountAsync(account.Id, ct)).Single();
        return new Scenario(service, factory.Session, clock, account.Id, inbox.Id);
    }

    /// <summary>
    /// Reads the cached flag states of the INBOX through a fresh context.
    /// </summary>
    /// <param name="db">The test database.</param>
    /// <param name="scenario">The scenario.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The states ordered by UID.</returns>
    private static async Task<IReadOnlyList<MessageFlagState>> StatesAsync(TestDatabase db, Scenario scenario, CancellationToken ct)
    {
        await using var verify = db.CreateVerifier();
        return await verify.Messages().GetFlagStatesAsync(scenario.AccountId, scenario.FolderId, ct);
    }

    /// <summary>
    /// Reads the stored INBOX through a fresh context.
    /// </summary>
    /// <param name="db">The test database.</param>
    /// <param name="scenario">The scenario.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The folder.</returns>
    private static async Task<MailFolder> FolderAsync(TestDatabase db, Scenario scenario, CancellationToken ct)
    {
        await using var verify = db.CreateVerifier();
        return (await verify.Folders().GetByAccountAsync(scenario.AccountId, ct)).Single();
    }

    /// <summary>
    /// Verifies the first sync reads every flag and stores the server's mod-sequence.
    /// </summary>
    [Fact]
    public async Task Sync_FirstPull_ReadsAllFlagsAndStoresModSeq()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);

        var scenario = await SeedAsync(db, true, [1, 2, 3], ct);

        scenario.Session.FetchFlagsSinceModSeqs.Should().Equal([null]);
        var folder = await FolderAsync(db, scenario, ct);
        folder.HighestModSeq.Should().Be(100);
        folder.FlagsReconciledAt.Should().Be(scenario.Clock.Now);
    }

    /// <summary>
    /// Verifies a later sync asks only for changes, applies them and leaves the other messages alone.
    /// </summary>
    [Fact]
    public async Task Sync_AfterFullPull_ReadsOnlyChangedFlags()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var scenario = await SeedAsync(db, true, [1, 2, 3], ct);
        scenario.Session.SetServerFlags("INBOX", 2, true, false);
        scenario.Clock.Now = scenario.Clock.Now.AddMinutes(5);

        await scenario.Service.SyncAsync(scenario.AccountId, ct);

        scenario.Session.FetchFlagsSinceModSeqs.Should().Equal([null, 100L]);
        var states = await StatesAsync(db, scenario, ct);
        states.Select(s => s.Uid).Should().Equal(1u, 2u, 3u);
        states.Single(s => s.Uid == 2).IsRead.Should().BeTrue();
        states.Single(s => s.Uid == 1).IsRead.Should().BeFalse();
        var folder = await FolderAsync(db, scenario, ct);
        folder.HighestModSeq.Should().Be(101);
        folder.FlagsReconciledAt.Should().Be(scenario.Clock.Now.AddMinutes(-5));
    }

    /// <summary>
    /// Verifies a message missing from a changes-only answer is not taken for deleted, and a full pull later removes it.
    /// </summary>
    [Fact]
    public async Task Sync_ServerDeletion_IsNoticedByTheNextFullPullOnly()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var scenario = await SeedAsync(db, true, [1, 2], ct);
        scenario.Session.RemoveFromServer("INBOX", 1);
        scenario.Clock.Now = scenario.Clock.Now.AddMinutes(30);

        await scenario.Service.SyncAsync(scenario.AccountId, ct);

        (await StatesAsync(db, scenario, ct)).Select(s => s.Uid).Should().Equal(1u, 2u);

        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        await scenario.Service.SyncAsync(scenario.AccountId, ct);

        scenario.Session.FetchFlagsSinceModSeqs.Should().Equal([null, 100L, null]);
        (await StatesAsync(db, scenario, ct)).Select(s => s.Uid).Should().Equal(2u);
    }

    /// <summary>
    /// Verifies a message flagged as deleted is removed even by a changes-only pull.
    /// </summary>
    [Fact]
    public async Task Sync_IncrementalPull_RemovesMessageFlaggedDeleted()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var scenario = await SeedAsync(db, true, [1, 2], ct);
        scenario.Session.MarkDeletedOnServer("INBOX", 1);

        await scenario.Service.SyncAsync(scenario.AccountId, ct);

        scenario.Session.FetchFlagsSinceModSeqs.Should().Equal([null, 100L]);
        (await StatesAsync(db, scenario, ct)).Select(s => s.Uid).Should().Equal(2u);
    }

    /// <summary>
    /// Verifies a server without CONDSTORE is read in full every time, as before.
    /// </summary>
    [Fact]
    public async Task Sync_ServerWithoutModSeq_AlwaysReadsEverything()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var scenario = await SeedAsync(db, false, [1, 2], ct);
        scenario.Session.RemoveFromServer("INBOX", 1);

        await scenario.Service.SyncAsync(scenario.AccountId, ct);

        scenario.Session.FetchFlagsSinceModSeqs.Should().Equal([null, null]);
        (await StatesAsync(db, scenario, ct)).Select(s => s.Uid).Should().Equal(2u);
        (await FolderAsync(db, scenario, ct)).HighestModSeq.Should().BeNull();
    }

    /// <summary>
    /// Verifies a server whose mod-sequence went backwards is read in full again.
    /// </summary>
    [Fact]
    public async Task Sync_ServerModSeqWentBackwards_ReadsEverything()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var scenario = await SeedAsync(db, true, [1, 2], ct);
        scenario.Session.SetFolderModSeq("INBOX", 50);
        scenario.Session.RemoveFromServer("INBOX", 1);

        await scenario.Service.SyncAsync(scenario.AccountId, ct);

        (await StatesAsync(db, scenario, ct)).Select(s => s.Uid).Should().Equal(2u);
        var folder = await FolderAsync(db, scenario, ct);
        folder.HighestModSeq.Should().Be(50);
        folder.FlagsReconciledAt.Should().Be(scenario.Clock.Now);
    }

    /// <summary>
    /// Verifies history stored by the backfill makes the next pull read every flag, so a star set long ago is found.
    /// </summary>
    [Fact]
    public async Task Sync_AfterBackfillStoredMessages_ReadsEveryFlagOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);

        // UID 5 was starred before the first pull, so its mod-sequence is older than the stored one.
        var scenario = await SeedAsync(
            db,
            true,
            [.. Enumerable.Range(1, 30).Select(i => (uint)i)],
            ct,
            session => session.SetServerFlags("INBOX", 5, false, true));
        var backfill = new MailBackfillService(
            db.CreateFolderRepository(),
            db.CreateMessageRepository(),
            new MailSyncOptions(),
            NullLogger<MailBackfillService>.Instance);
        var batch = await backfill.BackfillBatchAsync(scenario.Session, scenario.AccountId, scenario.FolderId, ct);
        batch.Added.Should().BeGreaterThan(0);

        await scenario.Service.SyncAsync(scenario.AccountId, ct);

        scenario.Session.FetchFlagsSinceModSeqs.Should().Equal([null, null]);
        (await StatesAsync(db, scenario, ct)).Single(s => s.Uid == 5).IsFlagged.Should().BeTrue();

        // The full pull restores the cheap path.
        await scenario.Service.SyncAsync(scenario.AccountId, ct);
        scenario.Session.FetchFlagsSinceModSeqs.Last().Should().NotBeNull();
    }

    /// <summary>
    /// Verifies an empty answer that a search contradicts removes nothing and does not count as a full pull.
    /// </summary>
    [Fact]
    public async Task Sync_EmptyAnswerContradictedBySearch_RecordsNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var scenario = await SeedAsync(db, true, [1, 2], ct);
        var before = await FolderAsync(db, scenario, ct);
        scenario.Session.FetchFlagsReturnsEmpty = true;
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);

        await scenario.Service.SyncAsync(scenario.AccountId, ct);

        (await StatesAsync(db, scenario, ct)).Select(s => s.Uid).Should().Equal(1u, 2u);
        var after = await FolderAsync(db, scenario, ct);
        after.FlagsReconciledAt.Should().Be(before.FlagsReconciledAt);
        after.HighestModSeq.Should().Be(before.HighestModSeq);
    }

    /// <summary>
    /// Verifies a changed UIDVALIDITY forgets the mod-sequence, so the following pull reads every flag.
    /// </summary>
    [Fact]
    public async Task Sync_UidValidityChanged_ForgetsModSeqAndPullsEverything()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var scenario = await SeedAsync(db, true, [1, 2], ct);
        scenario.Session.UidValidity["INBOX"] = 2;

        await scenario.Service.SyncAsync(scenario.AccountId, ct);

        var folder = await FolderAsync(db, scenario, ct);
        folder.HighestModSeq.Should().BeNull();
        folder.FlagsReconciledAt.Should().BeNull();

        await scenario.Service.SyncAsync(scenario.AccountId, ct);

        scenario.Session.FetchFlagsSinceModSeqs.Should().Equal([null, null]);
        (await FolderAsync(db, scenario, ct)).HighestModSeq.Should().Be(100);
    }

    /// <summary>
    /// Verifies a changes-only pull does not overwrite a message whose local change is still pending.
    /// </summary>
    [Fact]
    public async Task Sync_IncrementalPull_KeepsPendingLocalChange()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var scenario = await SeedAsync(db, true, [1], ct);
        await using (var verify = db.CreateVerifier())
        {
            var context = await verify.AccountAsync(scenario.AccountId, ct);
            var message = await context.Messages.SingleAsync(m => m.Uid == 1, ct);
            message.SetRead(true);
            await context.SaveChangesAsync(ct);
        }

        // The push fails, so the message stays pending while the server holds other values.
        scenario.Session.SetFlagsFailure = new IOException("offline");
        scenario.Session.SetServerFlags("INBOX", 1, false, true);

        await scenario.Service.SyncAsync(scenario.AccountId, ct);

        scenario.Session.FetchFlagsSinceModSeqs.Should().Equal([null, 100L]);
        var state = (await StatesAsync(db, scenario, ct)).Single();
        state.IsRead.Should().BeTrue();
        state.IsFlagged.Should().BeFalse();
        state.IsFlagSyncPending.Should().BeTrue();
    }
}
