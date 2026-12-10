using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Swiftlet.Domain.Accounts;
using Swiftlet.Domain.Folders;
using Swiftlet.Domain.Labels;
using Swiftlet.Domain.Messages;
using Swiftlet.Infrastructure.Persistence.Repositories;

namespace Swiftlet.Infrastructure.Tests;

/// <summary>
/// Tests for <see cref="MessageRepository"/>, including FTS5 search.
/// </summary>
public class MessageRepositoryTests
{
    /// <summary>
    /// Builds a message with sensible defaults.
    /// </summary>
    /// <param name="account">The owning account.</param>
    /// <param name="folder">The containing folder.</param>
    /// <param name="uid">The IMAP UID.</param>
    /// <param name="subject">The subject.</param>
    /// <param name="body">The plain-text body.</param>
    /// <param name="sentAt">The sent time.</param>
    /// <param name="from">The sender address.</param>
    /// <returns>The message.</returns>
    private static MailMessage Build(
        MailAccount account,
        MailFolder folder,
        uint uid,
        string subject,
        string body,
        DateTimeOffset sentAt,
        string from = "alice@example.com")
    {
        return MailMessage.Create(account.Id, folder.Id, uid, subject, "Alice", from, "me@example.com", sentAt, body);
    }

    /// <summary>
    /// Verifies a saved message with attachments round-trips and orders newest first.
    /// </summary>
    [Fact]
    public async Task GetByFolderAsync_MultipleMessages_ReturnsNewestFirstWithAttachments()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var now = DateTimeOffset.UtcNow;
        var older = Build(account, folder, 1, "old", "body", now.AddHours(-2));
        var newer = Build(account, folder, 2, "new", "body", now);
        newer.AddAttachment("a.pdf", "application/pdf", 1234);
        await repository.AddAsync(older, ct);
        await repository.AddAsync(newer, ct);

        await using var verifyContext = db.CreateVerifier();
        var result = await verifyContext.Messages().GetByFolderAsync(account.Id, folder.Id, 0, 10, ct);

        result.Select(m => m.Subject).Should().Equal("new", "old");
        result[0].Attachments.Should().ContainSingle().Which.FileName.Should().Be("a.pdf");
        result[0].SentAt.Should().BeCloseTo(now, TimeSpan.FromMilliseconds(1));
    }

    /// <summary>
    /// Verifies the list queries leave the HTML body out but still say whether a message has one, and that the rest of the
    /// message (text, preview, attachments) is complete.
    /// </summary>
    [Fact]
    public async Task GetByFolderAsync_MessageWithHtml_LeavesBodyHtmlOutButKnowsItExists()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var now = DateTimeOffset.UtcNow;
        var rich = MailMessage.Create(account.Id, folder.Id, 1, "rich", "Alice", "a@example.com", "me@example.com", now, "plain words", "<p>rich</p>");
        rich.AddAttachment("a.pdf", "application/pdf", 10);
        await repository.AddAsync(rich, ct);
        await repository.AddAsync(Build(account, folder, 2, "plain", "only text", now.AddHours(-1)), ct);

        await using var verify = db.CreateVerifier();
        var listed = await verify.Messages().GetByFolderAsync(account.Id, folder.Id, 0, 10, ct);

        var first = listed[0];
        first.HasHtml.Should().BeTrue();
        first.IsBodyHtmlLoaded.Should().BeFalse();
        first.BodyHtml.Should().BeNull();
        first.BodyText.Should().Be("plain words");
        first.Preview.Should().Be("plain words");
        first.Attachments.Should().ContainSingle().Which.FileName.Should().Be("a.pdf");
        listed[1].HasHtml.Should().BeFalse();
    }

    /// <summary>
    /// Verifies every kind of list leaves the HTML body out, and that the body can be read on its own afterwards.
    /// </summary>
    [Fact]
    public async Task ListQueriesAndGetBodyHtmlAsync_MessageWithHtml_BodyOnlyComesFromTheDedicatedRead()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var message = MailMessage.Create(account.Id, folder.Id, 1, "needle", "Alice", "a@example.com", "me@example.com", DateTimeOffset.UtcNow, "haystack", "<p>rich</p>");
        await repository.AddAsync(message, ct);

        await using var verify = db.CreateVerifier();
        var messages = verify.Messages();
        var searched = await messages.SearchAsync(new MessageSearchCriteria { Text = "needle", AccountId = account.Id }, 0, 10, ct);
        var html = await messages.GetBodyHtmlAsync(account.Id, message.Id, ct);
        var none = await messages.GetBodyHtmlAsync(account.Id, Guid.NewGuid(), ct);

        searched.Should().ContainSingle().Which.IsBodyHtmlLoaded.Should().BeFalse();
        html.Should().Be("<p>rich</p>");
        none.Should().BeNull();
        (await messages.GetAsync(account.Id, message.Id, ct))!.BodyHtml.Should().Be("<p>rich</p>");
    }

    /// <summary>
    /// Verifies unread messages are counted per folder, leaving out read ones and those queued for deletion, and that a
    /// folder without unread messages is not listed.
    /// </summary>
    [Fact]
    public async Task CountUnreadByFolderAsync_MixedMessages_CountsUnreadNotPendingDelete()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var other = Guid.NewGuid();
        var unread = Build(account, folder, 1, "a", "b", DateTimeOffset.UtcNow);
        var read = Build(account, folder, 2, "a", "b", DateTimeOffset.UtcNow);
        read.SetRead(true);
        var queued = Build(account, folder, 3, "a", "b", DateTimeOffset.UtcNow);
        var second = Build(account, folder, 4, "a", "b", DateTimeOffset.UtcNow);
        foreach (var message in (MailMessage[])[unread, read, queued, second])
        {
            await repository.AddAsync(message, ct);
        }

        await repository.MarkDeletePendingAsync(account.Id, [queued.Id], ct);

        var counts = await repository.CountUnreadByFolderAsync(account.Id, ct);
        var handled = await new Swiftlet.Application.Queries.GetUnreadCountsQueryHandler(repository)
            .Handle(new Swiftlet.Application.Queries.GetUnreadCountsQuery(account.Id), ct);

        counts.Should().ContainSingle().Which.Should().Be(new KeyValuePair<Guid, int>(folder.Id, 2));
        counts.Should().NotContainKey(other);
        handled.Should().BeEquivalentTo(counts);
    }

    /// <summary>
    /// Counting per folder returns all and the unread cached messages, leaving out those queued for deletion.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task CountByFolderAsync_MixedMessages_CountsTotalAndUnreadNotPendingDelete()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var unread = Build(account, folder, 1, "a", "b", DateTimeOffset.UtcNow);
        var read = Build(account, folder, 2, "a", "b", DateTimeOffset.UtcNow);
        read.SetRead(true);
        var queued = Build(account, folder, 3, "a", "b", DateTimeOffset.UtcNow);
        foreach (var message in (MailMessage[])[unread, read, queued])
        {
            await repository.AddAsync(message, ct);
        }

        await repository.MarkDeletePendingAsync(account.Id, [queued.Id], ct);

        // Act
        var counts = await new Swiftlet.Application.Queries.GetFolderMessageCountsQueryHandler(repository)
            .Handle(new Swiftlet.Application.Queries.GetFolderMessageCountsQuery(account.Id), ct);

        // Assert
        counts.Should().ContainSingle().Which.Should().Be(new FolderMessageCount(folder.Id, 2, 1));
    }

    /// <summary>
    /// Verifies the unique (folder, UID) constraint is observable through <c>ExistsAsync</c>.
    /// </summary>
    [Fact]
    public async Task ExistsAsync_KnownAndUnknownUid_ReturnsExpected()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        await repository.AddAsync(Build(account, folder, 7, "s", "b", DateTimeOffset.UtcNow), ct);

        (await repository.ExistsAsync(account.Id, folder.Id, 7, ct)).Should().BeTrue();
        (await repository.ExistsAsync(account.Id, folder.Id, 8, ct)).Should().BeFalse();
    }

    /// <summary>
    /// Verifies a multi-term query requires every term to match.
    /// </summary>
    [Fact]
    public async Task SearchAsync_MultipleTerms_RequiresAllTerms()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        await repository.AddAsync(Build(account, folder, 1, "Quarterly report", "revenue grew", DateTimeOffset.UtcNow), ct);
        await repository.AddAsync(Build(account, folder, 2, "Lunch plans", "revenue lunch", DateTimeOffset.UtcNow), ct);

        var result = await repository.SearchAsync("report revenue", null, 0, 10, ct);

        result.Should().ContainSingle().Which.Subject.Should().Be("Quarterly report");
    }

    /// <summary>
    /// Verifies Chinese text is searchable (trigram tokenizer).
    /// </summary>
    [Fact]
    public async Task SearchAsync_ChineseSubstring_FindsMessage()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        await repository.AddAsync(Build(account, folder, 1, "项目周报", "本周完成了邮件同步模块", DateTimeOffset.UtcNow), ct);

        (await repository.SearchAsync("同步模块", null, 0, 10, ct)).Should().HaveCount(1);
        (await repository.SearchAsync("周报", null, 0, 10, ct)).Should().HaveCount(1);
    }

    /// <summary>
    /// Verifies skip and take cut non-overlapping pages from the merged, newest-first results of several accounts.
    /// </summary>
    [Fact]
    public async Task SearchAsync_SkipAndTake_PagesAcrossAccountsNewestFirst()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account1, folder1) = await db.SeedAccountAsync(ct);
        var (account2, folder2) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var now = DateTimeOffset.UtcNow;
        for (var i = 1; i <= 5; i++)
        {
            await repository.AddAsync(Build(account1, folder1, (uint)i, $"invoice a{i}", "text", now.AddMinutes(i * 2)), ct);
            await repository.AddAsync(Build(account2, folder2, (uint)i, $"invoice b{i}", "text", now.AddMinutes((i * 2) + 1)), ct);
        }

        var first = await repository.SearchAsync("invoice", null, 0, 4, ct);
        var second = await repository.SearchAsync("invoice", null, 4, 4, ct);
        var third = await repository.SearchAsync("invoice", null, 8, 4, ct);
        var beyond = await repository.SearchAsync("invoice", null, 20, 4, ct);

        first.Select(m => m.Subject).Should().Equal("invoice b5", "invoice a5", "invoice b4", "invoice a4");
        second.Select(m => m.Subject).Should().Equal("invoice b3", "invoice a3", "invoice b2", "invoice a2");
        third.Select(m => m.Subject).Should().Equal("invoice b1", "invoice a1");
        beyond.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies the account filter restricts results.
    /// </summary>
    [Fact]
    public async Task SearchAsync_AccountFilter_ExcludesOtherAccounts()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account1, folder1) = await db.SeedAccountAsync(ct);
        var (account2, folder2) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        await repository.AddAsync(Build(account1, folder1, 1, "invoice", "text", DateTimeOffset.UtcNow), ct);
        await repository.AddAsync(Build(account2, folder2, 1, "invoice", "text", DateTimeOffset.UtcNow), ct);

        (await repository.SearchAsync("invoice", null, 0, 10, ct)).Should().HaveCount(2);
        (await repository.SearchAsync("invoice", account1.Id, 0, 10, ct)).Should().ContainSingle()
            .Which.AccountId.Should().Be(account1.Id);
    }

    /// <summary>
    /// Verifies a query containing quotes is treated as literal text instead of FTS syntax.
    /// </summary>
    [Fact]
    public async Task SearchAsync_QueryWithFtsSyntaxCharacters_DoesNotThrow()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        await repository.AddAsync(Build(account, folder, 1, "hello world", "text", DateTimeOffset.UtcNow), ct);

        var result = await repository.SearchAsync("\"hello* OR (world", null, 0, 10, ct);

        result.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies short terms fall back to LIKE and wildcards are escaped.
    /// </summary>
    [Fact]
    public async Task SearchAsync_ShortTerm_UsesLikeFallback()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        await repository.AddAsync(Build(account, folder, 1, "周报", "100% done", DateTimeOffset.UtcNow), ct);
        await repository.AddAsync(Build(account, folder, 2, "other", "nothing", DateTimeOffset.UtcNow), ct);

        (await repository.SearchAsync("周报", null, 0, 10, ct)).Should().ContainSingle();
        (await repository.SearchAsync("%", null, 0, 10, ct)).Should().ContainSingle()
            .Which.BodyText.Should().Contain("100%");
    }

    /// <summary>
    /// Verifies the FTS index follows updates and deletes through triggers.
    /// </summary>
    [Fact]
    public async Task SearchAsync_AfterDelete_NoLongerFindsMessage()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var message = Build(account, folder, 1, "disappearing", "text", DateTimeOffset.UtcNow);
        await repository.AddAsync(message, ct);
        (await repository.SearchAsync("disappearing", null, 0, 10, ct)).Should().HaveCount(1);

        var accountContext = await db.AccountContextAsync(account.Id, ct);
        accountContext.Messages.Remove(message);
        await accountContext.SaveChangesAsync(ct);

        (await repository.SearchAsync("disappearing", null, 0, 10, ct)).Should().BeEmpty();
    }

    /// <summary>
    /// Verifies a blank query returns nothing.
    /// </summary>
    [Fact]
    public async Task SearchAsync_BlankQuery_ReturnsEmpty()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var repository = db.CreateMessageRepository();

        (await repository.SearchAsync("   ", null, 0, 10, ct)).Should().BeEmpty();
    }

    /// <summary>
    /// Verifies the unified inbox merges the inboxes of all accounts, newest first.
    /// </summary>
    [Fact]
    public async Task GetUnifiedInboxAsync_TwoAccounts_ReturnsBothInboxesNewestFirst()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account1, inbox1) = await db.SeedAccountAsync(ct);
        var (account2, inbox2) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var now = DateTimeOffset.UtcNow;
        await repository.AddAsync(Build(account1, inbox1, 1, "a-old", "b", now.AddHours(-3)), ct);
        await repository.AddAsync(Build(account2, inbox2, 1, "b-mid", "b", now.AddHours(-2)), ct);
        await repository.AddAsync(Build(account1, inbox1, 2, "a-new", "b", now.AddHours(-1)), ct);

        await using var verifyContext = db.CreateVerifier();
        var result = await verifyContext.Messages().GetUnifiedInboxAsync(0, 10, ct);

        result.Select(m => m.Subject).Should().Equal("a-new", "b-mid", "a-old");
    }

    /// <summary>
    /// Verifies folders other than the inbox are excluded from the unified inbox.
    /// </summary>
    [Fact]
    public async Task GetUnifiedInboxAsync_IgnoresNonInboxFolders()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, inbox) = await db.SeedAccountAsync(ct);
        var sent = MailFolder.Create(account.Id, "Sent", "Sent", FolderRole.Sent);
        await db.CreateFolderRepository().AddAsync(sent, ct);
        var repository = db.CreateMessageRepository();
        await repository.AddAsync(Build(account, inbox, 1, "in-inbox", "b", DateTimeOffset.UtcNow), ct);
        await repository.AddAsync(Build(account, sent, 1, "in-sent", "b", DateTimeOffset.UtcNow), ct);

        var result = await repository.GetUnifiedInboxAsync(0, 10, ct);

        result.Select(m => m.Subject).Should().Equal("in-inbox");
    }

    /// <summary>
    /// Verifies skip and take page through the unified inbox.
    /// </summary>
    [Fact]
    public async Task GetUnifiedInboxAsync_Paging_SkipAndTake()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, inbox) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var now = DateTimeOffset.UtcNow;
        for (var i = 1u; i <= 5; i++)
        {
            await repository.AddAsync(Build(account, inbox, i, $"m{i}", "b", now.AddMinutes(i)), ct);
        }

        var result = await repository.GetUnifiedInboxAsync(1, 2, ct);

        result.Select(m => m.Subject).Should().Equal("m4", "m3");
    }

    /// <summary>
    /// Verifies the label query spans accounts and ignores unlabelled messages.
    /// </summary>
    [Fact]
    public async Task GetByLabelAsync_ReturnsOnlyLabelledMessagesAcrossAccounts()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account1, inbox1) = await db.SeedAccountAsync(ct);
        var (account2, inbox2) = await db.SeedAccountAsync(ct);
        var label = Label.Create("Work", "#112233");
        db.Context.Labels.Add(label);
        await db.Context.SaveChangesAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var first = Build(account1, inbox1, 1, "first", "b", now.AddHours(-1));
        var second = Build(account2, inbox2, 1, "second", "b", now);
        var unlabelled = Build(account1, inbox1, 2, "plain", "b", now);
        first.AddLabel(label);
        second.AddLabel(label);
        var repository = db.CreateMessageRepository();
        await repository.AddRangeAsync([first, second, unlabelled], ct);
        await repository.SaveLabelsAsync(first, ct);
        await repository.SaveLabelsAsync(second, ct);

        await using var verifyContext = db.CreateVerifier();
        var result = await verifyContext.Messages().GetByLabelAsync(label.Id, 0, 10, ct);

        result.Select(m => m.Subject).Should().Equal("second", "first");
        result[0].Labels.Should().ContainSingle().Which.Name.Should().Be("Work");
    }

    /// <summary>
    /// Verifies the label links come back with the read state of their message, across accounts, once per label.
    /// </summary>
    [Fact]
    public async Task GetLabeledMessageStatesAsync_TwoAccountsAndLabels_ReturnsOneEntryPerLinkWithReadState()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account1, inbox1) = await db.SeedAccountAsync(ct);
        var (account2, inbox2) = await db.SeedAccountAsync(ct);
        var work = Label.Create("Work", "#112233");
        var travel = Label.Create("Travel", "#445566");
        db.Context.Labels.AddRange(work, travel);
        await db.Context.SaveChangesAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var unread = Build(account1, inbox1, 1, "unread", "b", now);
        var read = Build(account2, inbox2, 1, "read", "b", now);
        var plain = Build(account1, inbox1, 2, "plain", "b", now);
        read.SetRead(true);
        unread.AddLabel(work);
        unread.AddLabel(travel);
        read.AddLabel(work);
        var repository = db.CreateMessageRepository();
        await repository.AddRangeAsync([unread, read, plain], ct);
        await repository.SaveLabelsAsync(unread, ct);
        await repository.SaveLabelsAsync(read, ct);

        await using var verify = db.CreateVerifier();
        var states = await verify.Messages().GetLabeledMessageStatesAsync(ct);

        states.Should().HaveCount(3);
        states.Should().Contain(new LabeledMessageState(work.Id, unread.Id, false));
        states.Should().Contain(new LabeledMessageState(travel.Id, unread.Id, false));
        states.Should().Contain(new LabeledMessageState(work.Id, read.Id, true));
    }

    /// <summary>
    /// Verifies the label stats query counts a message with two labels once for both together.
    /// </summary>
    [Fact]
    public async Task GetLabelStatsQuery_MessageWithTwoLabels_IsCountedOnceForTheGroup()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, inbox) = await db.SeedAccountAsync(ct);
        var work = Label.Create("Work", "#112233");
        var travel = Label.Create("Travel", "#445566");
        db.Context.Labels.AddRange(work, travel);
        await db.Context.SaveChangesAsync(ct);
        var message = Build(account, inbox, 1, "both", "b", DateTimeOffset.UtcNow);
        message.AddLabel(work);
        message.AddLabel(travel);
        var repository = db.CreateMessageRepository();
        await repository.AddRangeAsync([message], ct);
        await repository.SaveLabelsAsync(message, ct);

        var stats = await new Swiftlet.Application.Queries.GetLabelStatsQueryHandler(repository)
            .Handle(new Swiftlet.Application.Queries.GetLabelStatsQuery(), ct);

        stats.Count(work.Id).Should().Be(new Swiftlet.Application.Messages.LabelCount(1, 1));
        stats.CountDistinct([work.Id, travel.Id]).Should().Be(new Swiftlet.Application.Messages.LabelCount(1, 1));
    }

    /// <summary>
    /// Verifies the label stats do not count a labelled message that sits in the Trash folder.
    /// </summary>
    [Fact]
    public async Task GetLabelStatsQuery_MessageInTrash_IsNotCounted()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, inbox) = await db.SeedAccountAsync(ct);
        var trash = MailFolder.Create(account.Id, "Trash", "Trash", FolderRole.Trash);
        await db.CreateFolderRepository().AddAsync(trash, ct);
        var label = Label.Create("Work", "#112233");
        db.Context.Labels.Add(label);
        await db.Context.SaveChangesAsync(ct);
        var inInbox = Build(account, inbox, 1, "inbox", "b", DateTimeOffset.UtcNow);
        var inTrash = Build(account, trash, 1, "trash", "b", DateTimeOffset.UtcNow);
        inInbox.AddLabel(label);
        inTrash.AddLabel(label);
        var repository = db.CreateMessageRepository();
        await repository.AddRangeAsync([inInbox, inTrash], ct);
        await repository.SaveLabelsAsync(inInbox, ct);
        await repository.SaveLabelsAsync(inTrash, ct);

        var stats = await new Swiftlet.Application.Queries.GetLabelStatsQueryHandler(repository)
            .Handle(new Swiftlet.Application.Queries.GetLabelStatsQuery(), ct);

        stats.Count(label.Id).Should().Be(new Swiftlet.Application.Messages.LabelCount(1, 1));
    }

    /// <summary>
    /// Verifies a search of an account or of all accounts leaves out Trash and Junk, while a search of that folder finds them.
    /// </summary>
    [Fact]
    public async Task SearchAsync_TrashAndJunk_OnlyFoundWhenThatFolderIsSearched()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, inbox) = await db.SeedAccountAsync(ct);
        var trash = MailFolder.Create(account.Id, "Trash", "Trash", FolderRole.Trash);
        var junk = MailFolder.Create(account.Id, "Junk", "Junk", FolderRole.Junk);
        await db.CreateFolderRepository().AddAsync(trash, ct);
        await db.CreateFolderRepository().AddAsync(junk, ct);
        var repository = db.CreateMessageRepository();
        await repository.AddRangeAsync(
            [
                Build(account, inbox, 1, "invoice inbox", "b", DateTimeOffset.UtcNow),
                Build(account, trash, 1, "invoice trash", "b", DateTimeOffset.UtcNow),
                Build(account, junk, 1, "invoice junk", "b", DateTimeOffset.UtcNow),
            ],
            ct);

        var everywhere = await repository.SearchAsync(new MessageSearchCriteria { Text = "invoice" }, 0, 10, ct);
        var ofAccount = await repository.SearchAsync(new MessageSearchCriteria { Text = "invoice", AccountId = account.Id }, 0, 10, ct);
        var inTrash = await repository.SearchAsync(new MessageSearchCriteria { Text = "invoice", AccountId = account.Id, FolderId = trash.Id }, 0, 10, ct);
        var inJunk = await repository.SearchAsync(new MessageSearchCriteria { Text = "invoice", AccountId = account.Id, FolderId = junk.Id }, 0, 10, ct);

        everywhere.Select(m => m.Subject).Should().Equal("invoice inbox");
        ofAccount.Select(m => m.Subject).Should().Equal("invoice inbox");
        inTrash.Select(m => m.Subject).Should().Equal("invoice trash");
        inJunk.Select(m => m.Subject).Should().Equal("invoice junk");
    }

    /// <summary>
    /// Verifies a message whose only other copy sits in Trash is still found through its All Mail copy.
    /// </summary>
    [Fact]
    public async Task SearchAsync_AllMailCopyWithOtherCopyInTrash_StaysVisible()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, inbox) = await db.SeedAccountAsync(ct);
        var trash = MailFolder.Create(account.Id, "Trash", "Trash", FolderRole.Trash);
        var allMail = MailFolder.Create(account.Id, "All Mail", "All Mail", FolderRole.AllMail);
        await db.CreateFolderRepository().AddAsync(trash, ct);
        await db.CreateFolderRepository().AddAsync(allMail, ct);
        var inTrash = BuildWithId(account, trash, 1, "report", "<same@x>");
        var inAllMail = BuildWithId(account, allMail, 1, "report", "<same@x>");
        var repository = db.CreateMessageRepository();
        await repository.AddRangeAsync([inTrash, inAllMail], ct);

        var found = await repository.SearchAsync(new MessageSearchCriteria { Text = "report" }, 0, 10, ct);

        found.Should().ContainSingle().Which.FolderId.Should().Be(allMail.Id);
    }

    /// <summary>
    /// Verifies the junk folder the user chose is left out of an account search although its role is not Junk.
    /// </summary>
    [Fact]
    public async Task SearchAsync_ChosenJunkFolder_IsLeftOut()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, inbox) = await db.SeedAccountAsync(ct);
        var spam = MailFolder.Create(account.Id, "Spam", "Spam", FolderRole.Other);
        await db.CreateFolderRepository().AddAsync(spam, ct);
        account.ChangeJunkFolder("Spam");
        await db.Context.SaveChangesAsync(ct);
        var repository = db.CreateMessageRepository();
        await repository.AddRangeAsync(
            [Build(account, inbox, 1, "offer inbox", "b", DateTimeOffset.UtcNow), Build(account, spam, 1, "offer spam", "b", DateTimeOffset.UtcNow)],
            ct);

        var found = await repository.SearchAsync(new MessageSearchCriteria { Text = "offer" }, 0, 10, ct);

        found.Select(m => m.Subject).Should().Equal("offer inbox");
    }

    /// <summary>
    /// Verifies a message queued for deletion, and a link whose message is not cached, are left out.
    /// </summary>
    [Fact]
    public async Task GetLabeledMessageStatesAsync_PendingDeleteAndMissingMessage_AreLeftOut()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, inbox) = await db.SeedAccountAsync(ct);
        var label = Label.Create("Work", "#112233");
        db.Context.Labels.Add(label);
        await db.Context.SaveChangesAsync(ct);
        var kept = Build(account, inbox, 1, "kept", "b", DateTimeOffset.UtcNow);
        var pending = Build(account, inbox, 2, "pending", "b", DateTimeOffset.UtcNow);
        kept.AddLabel(label);
        pending.AddLabel(label);
        var repository = db.CreateMessageRepository();
        await repository.AddRangeAsync([kept, pending], ct);
        await repository.SaveLabelsAsync(kept, ct);
        await repository.SaveLabelsAsync(pending, ct);
        db.Context.MessageLabels.Add(new Swiftlet.Infrastructure.Persistence.MessageLabel { MessageId = Guid.NewGuid(), LabelId = label.Id, AccountId = account.Id });
        await db.Context.SaveChangesAsync(ct);
        await repository.MarkDeletePendingAsync(account.Id, [pending.Id], ct);

        await using var verify = db.CreateVerifier();
        var states = await verify.Messages().GetLabeledMessageStatesAsync(ct);

        states.Should().ContainSingle().Which.MessageId.Should().Be(kept.Id);
    }

    /// <summary>
    /// Verifies labelled messages in a Trash or Junk folder are left out of the label list and the label states.
    /// </summary>
    /// <param name="role">The role of the folder holding the second message.</param>
    [Theory]
    [InlineData(FolderRole.Trash)]
    [InlineData(FolderRole.Junk)]
    public async Task LabelQueries_MessageInTrashOrJunkFolder_IsLeftOut(FolderRole role)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, inbox) = await db.SeedAccountAsync(ct);
        var discarded = MailFolder.Create(account.Id, "Discarded", "Discarded", role);
        await db.CreateFolderRepository().AddAsync(discarded, ct);
        var label = Label.Create("Work", "#112233");
        db.Context.Labels.Add(label);
        await db.Context.SaveChangesAsync(ct);
        var kept = Build(account, inbox, 1, "kept", "b", DateTimeOffset.UtcNow);
        var gone = Build(account, discarded, 1, "gone", "b", DateTimeOffset.UtcNow);
        kept.AddLabel(label);
        gone.AddLabel(label);
        var repository = db.CreateMessageRepository();
        await repository.AddRangeAsync([kept, gone], ct);
        await repository.SaveLabelsAsync(kept, ct);
        await repository.SaveLabelsAsync(gone, ct);

        await using var verify = db.CreateVerifier();
        var listed = await verify.Messages().GetByLabelAsync(label.Id, 0, 10, ct);
        var states = await verify.Messages().GetLabeledMessageStatesAsync(ct);

        listed.Should().ContainSingle().Which.Id.Should().Be(kept.Id);
        states.Should().ContainSingle().Which.MessageId.Should().Be(kept.Id);
    }

    /// <summary>
    /// Verifies labelled messages in the junk folder the user chose for the account are left out as well, although the
    /// folder has no Junk role.
    /// </summary>
    [Fact]
    public async Task LabelQueries_MessageInChosenJunkFolder_IsLeftOut()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, inbox) = await db.SeedAccountAsync(ct);
        var bulk = MailFolder.Create(account.Id, "Bulk", "Bulk", FolderRole.Other);
        await db.CreateFolderRepository().AddAsync(bulk, ct);
        account.ChangeJunkFolder("Bulk");
        db.Context.Accounts.Update(account);
        var label = Label.Create("Work", "#112233");
        db.Context.Labels.Add(label);
        await db.Context.SaveChangesAsync(ct);
        var kept = Build(account, inbox, 1, "kept", "b", DateTimeOffset.UtcNow);
        var gone = Build(account, bulk, 1, "gone", "b", DateTimeOffset.UtcNow);
        kept.AddLabel(label);
        gone.AddLabel(label);
        var repository = db.CreateMessageRepository();
        await repository.AddRangeAsync([kept, gone], ct);
        await repository.SaveLabelsAsync(kept, ct);
        await repository.SaveLabelsAsync(gone, ct);

        await using var verify = db.CreateVerifier();
        var listed = await verify.Messages().GetByLabelAsync(label.Id, 0, 10, ct);
        var states = await verify.Messages().GetLabeledMessageStatesAsync(ct);

        listed.Should().ContainSingle().Which.Id.Should().Be(kept.Id);
        states.Should().ContainSingle().Which.MessageId.Should().Be(kept.Id);
    }

    /// <summary>
    /// Verifies a message moved out of Trash shows up under its label again, because the link was kept.
    /// </summary>
    [Fact]
    public async Task GetByLabelAsync_MessageMovedBackFromTrash_ReturnsWithLabel()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, inbox) = await db.SeedAccountAsync(ct);
        var trash = MailFolder.Create(account.Id, "Trash", "Trash", FolderRole.Trash);
        await db.CreateFolderRepository().AddAsync(trash, ct);
        var label = Label.Create("Work", "#112233");
        db.Context.Labels.Add(label);
        await db.Context.SaveChangesAsync(ct);
        var message = Build(account, trash, 1, "restored", "b", DateTimeOffset.UtcNow);
        message.AddLabel(label);
        var repository = db.CreateMessageRepository();
        await repository.AddRangeAsync([message], ct);
        await repository.SaveLabelsAsync(message, ct);
        (await repository.GetByLabelAsync(label.Id, 0, 10, ct)).Should().BeEmpty();

        await repository.MoveToFolderAsync(account.Id, inbox.Id, [(message.Id, 7u)], ct);

        await using var verify = db.CreateVerifier();
        var listed = await verify.Messages().GetByLabelAsync(label.Id, 0, 10, ct);
        listed.Should().ContainSingle().Which.Labels.Should().ContainSingle().Which.Name.Should().Be("Work");
    }

    /// <summary>
    /// Verifies a link left over from a removed account is skipped without creating a database for that account.
    /// </summary>
    [Fact]
    public async Task LabelQueries_LinkOfRemovedAccount_IsSkippedWithoutCreatingItsDatabase()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, inbox) = await db.SeedAccountAsync(ct);
        var label = Label.Create("Work", "#112233");
        db.Context.Labels.Add(label);
        await db.Context.SaveChangesAsync(ct);
        var kept = Build(account, inbox, 1, "kept", "b", DateTimeOffset.UtcNow);
        kept.AddLabel(label);
        var repository = db.CreateMessageRepository();
        await repository.AddRangeAsync([kept], ct);
        await repository.SaveLabelsAsync(kept, ct);
        var removed = Guid.NewGuid();
        db.Context.MessageLabels.Add(new Swiftlet.Infrastructure.Persistence.MessageLabel { MessageId = Guid.NewGuid(), LabelId = label.Id, AccountId = removed });
        await db.Context.SaveChangesAsync(ct);

        await using var verify = db.CreateVerifier();
        var states = await verify.Messages().GetLabeledMessageStatesAsync(ct);
        var listed = await verify.Messages().GetByLabelAsync(label.Id, 0, 10, ct);

        states.Should().ContainSingle().Which.MessageId.Should().Be(kept.Id);
        listed.Should().ContainSingle().Which.Id.Should().Be(kept.Id);
        db.Factory.OpenAccounts.Should().NotContain(removed);
    }

    /// <summary>
    /// Verifies deleting a message removes its attachments and label links but keeps the label.
    /// </summary>
    [Fact]
    public async Task DeleteAsync_RemovesMessageAttachmentsAndLabelLinks()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var label = Label.Create("Work", "#112233");
        db.Context.Labels.Add(label);
        await db.Context.SaveChangesAsync(ct);
        var message = Build(account, folder, 1, "s", "b", DateTimeOffset.UtcNow);
        message.AddAttachment("a.pdf", "application/pdf", 10);
        message.AddLabel(label);
        var repository = db.CreateMessageRepository();
        await repository.AddAsync(message, ct);
        await repository.SaveLabelsAsync(message, ct);

        await repository.DeleteAsync(account.Id, message.Id, ct);

        await using var verifyContext = db.CreateVerifier();
        var accountContext = await verifyContext.AccountAsync(account.Id, ct);
        accountContext.Messages.Should().BeEmpty();
        accountContext.Attachments.Should().BeEmpty();
        verifyContext.Global.Labels.Should().ContainSingle();
        var links = await verifyContext.Global.Database
            .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM MessageLabels")
            .SingleAsync(ct);
        links.Should().Be(0);
    }

    /// <summary>
    /// Verifies deleting an unknown message does nothing.
    /// </summary>
    [Fact]
    public async Task DeleteAsync_Unknown_IsNoOp()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        await repository.AddAsync(Build(account, folder, 1, "keep", "b", DateTimeOffset.UtcNow), ct);

        await repository.DeleteAsync(account.Id, Guid.NewGuid(), ct);

        (await repository.GetByFolderAsync(account.Id, folder.Id, 0, 10, ct)).Should().ContainSingle();
    }

    /// <summary>
    /// Verifies deleting a message also removes it from the full-text index.
    /// </summary>
    [Fact]
    public async Task SearchAsync_AfterDelete_NoLongerMatches()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var message = Build(account, folder, 1, "vanishing", "text", DateTimeOffset.UtcNow);
        await repository.AddAsync(message, ct);
        (await repository.SearchAsync("vanishing", null, 0, 10, ct)).Should().HaveCount(1);

        await repository.DeleteAsync(account.Id, message.Id, ct);

        (await repository.SearchAsync("vanishing", null, 0, 10, ct)).Should().BeEmpty();
    }

    /// <summary>
    /// Verifies search results carry their labels.
    /// </summary>
    [Fact]
    public async Task SearchAsync_LoadsLabels()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var label = Label.Create("Work", "#112233");
        db.Context.Labels.Add(label);
        await db.Context.SaveChangesAsync(ct);
        var message = Build(account, folder, 1, "labelled subject", "text", DateTimeOffset.UtcNow);
        message.AddLabel(label);
        var repository = db.CreateMessageRepository();
        await repository.AddAsync(message, ct);
        await repository.SaveLabelsAsync(message, ct);

        await using var verifyContext = db.CreateVerifier();
        var result = await verifyContext.Messages().SearchAsync("labelled", null, 0, 10, ct);

        result.Should().ContainSingle().Which.Labels.Should().ContainSingle();
    }

    /// <summary>
    /// Verifies only pending messages of the requested folder are returned, untracked and ordered by UID.
    /// </summary>
    [Fact]
    public async Task GetPendingFlagStatesAsync_ReturnsOnlyPendingOfThatFolder()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var other = MailFolder.Create(account.Id, "Archive", "Archive", FolderRole.Archive);
        await db.CreateFolderRepository().AddAsync(other, ct);
        var repository = db.CreateMessageRepository();
        var pending = Build(account, folder, 1, "pending", "b", DateTimeOffset.UtcNow);
        var clean = Build(account, folder, 2, "clean", "b", DateTimeOffset.UtcNow);
        var otherFolder = Build(account, other, 1, "other", "b", DateTimeOffset.UtcNow);
        await repository.AddRangeAsync([pending, clean, otherFolder], ct);
        pending.SetRead(true);
        otherFolder.SetRead(true);
        await repository.SaveChangesAsync(ct);
        await using var verify = db.CreateVerifier();

        var result = await verify.Messages().GetPendingFlagStatesAsync(account.Id, folder.Id, ct);

        result.Should().ContainSingle().Which.Should().Be(new MessageFlagState(pending.Id, 1, true, false, true));
        (await verify.AccountAsync(account.Id, ct)).ChangeTracker.Entries().Should().BeEmpty();
    }

    /// <summary>
    /// Verifies the flag state query returns every message of the folder ordered by UID without tracking them.
    /// </summary>
    [Fact]
    public async Task GetFlagStatesAsync_ReturnsFolderMessagesOrderedByUidUntracked()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var other = MailFolder.Create(account.Id, "Archive", "Archive", FolderRole.Archive);
        await db.CreateFolderRepository().AddAsync(other, ct);
        var repository = db.CreateMessageRepository();
        var nine = Build(account, folder, 9, "nine", "b", DateTimeOffset.UtcNow);
        nine.SetFlagged(true);
        await repository.AddRangeAsync(
            [
                Build(account, folder, 5, "five", "b", DateTimeOffset.UtcNow),
                Build(account, folder, 2, "two", "b", DateTimeOffset.UtcNow),
                nine,
                Build(account, other, 1, "elsewhere", "b", DateTimeOffset.UtcNow),
            ],
            ct);
        await using var verify = db.CreateVerifier();

        var result = await verify.Messages().GetFlagStatesAsync(account.Id, folder.Id, ct);

        result.Select(m => m.Uid).Should().Equal(2u, 5u, 9u);
        result[2].Should().Be(new MessageFlagState(nine.Id, 9, false, true, true));
        (await verify.AccountAsync(account.Id, ct)).ChangeTracker.Entries().Should().BeEmpty();
    }

    /// <summary>
    /// Verifies applying server flags updates clean rows and skips rows with a pending local change.
    /// </summary>
    [Fact]
    public async Task ApplyServerFlagsAsync_UpdatesCleanRowAndSkipsPendingRow()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var clean = Build(account, folder, 1, "clean", "b", DateTimeOffset.UtcNow);
        var pending = Build(account, folder, 2, "pending", "b", DateTimeOffset.UtcNow);
        await repository.AddRangeAsync([clean, pending], ct);
        pending.SetRead(true);
        await repository.SaveChangesAsync(ct);

        var cleanRows = await repository.ApplyServerFlagsAsync(account.Id, clean.Id, true, true, ct);
        var pendingRows = await repository.ApplyServerFlagsAsync(account.Id, pending.Id, false, true, ct);

        cleanRows.Should().Be(1);
        pendingRows.Should().Be(0);
        await using var verify = db.CreateVerifier();
        var states = await verify.Messages().GetFlagStatesAsync(account.Id, folder.Id, ct);
        states[0].Should().Be(new MessageFlagState(clean.Id, 1, true, true, false));
        states[1].Should().Be(new MessageFlagState(pending.Id, 2, true, false, true));
    }

    /// <summary>
    /// Verifies the pending marker is cleared only for rows whose values still equal the pushed ones.
    /// </summary>
    [Fact]
    public async Task ClearFlagSyncPendingAsync_ClearsOnlyRowsWhoseValuesStillMatch()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var same = Build(account, folder, 1, "same", "b", DateTimeOffset.UtcNow);
        var changed = Build(account, folder, 2, "changed", "b", DateTimeOffset.UtcNow);
        await repository.AddRangeAsync([same, changed], ct);
        same.SetRead(true);
        changed.SetRead(true);
        await repository.SaveChangesAsync(ct);
        var pushed = await repository.GetPendingFlagStatesAsync(account.Id, folder.Id, ct);
        // The user stars the second message after the states were loaded.
        await using (var other = db.CreateVerifier())
        {
            var otherContext = await other.AccountAsync(account.Id, ct);
            var loaded = await otherContext.Messages.SingleAsync(m => m.Id == changed.Id, ct);
            loaded.SetFlagged(true);
            await otherContext.SaveChangesAsync(ct);
        }

        var cleared = await repository.ClearFlagSyncPendingAsync(account.Id, pushed, ct);

        cleared.Should().Be(1);
        await using var verify = db.CreateVerifier();
        var states = await verify.Messages().GetFlagStatesAsync(account.Id, folder.Id, ct);
        states[0].IsFlagSyncPending.Should().BeFalse();
        states[1].Should().Be(new MessageFlagState(changed.Id, 2, true, true, true));
    }

    /// <summary>
    /// Verifies clearing with no pushed states does nothing.
    /// </summary>
    [Fact]
    public async Task ClearFlagSyncPendingAsync_Empty_ReturnsZero()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);

        var cleared = await db.CreateMessageRepository().ClearFlagSyncPendingAsync(Guid.NewGuid(), [], ct);

        cleared.Should().Be(0);
    }

    /// <summary>
    /// Verifies a range delete removes messages, attachments and label links but keeps other messages and labels.
    /// </summary>
    [Fact]
    public async Task DeleteRangeAsync_RemovesMessagesAttachmentsAndLabelLinks()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var label = Label.Create("Work", "#112233");
        db.Context.Labels.Add(label);
        await db.Context.SaveChangesAsync(ct);
        var first = Build(account, folder, 1, "first", "b", DateTimeOffset.UtcNow);
        var second = Build(account, folder, 2, "second", "b", DateTimeOffset.UtcNow);
        var keep = Build(account, folder, 3, "keepme", "b", DateTimeOffset.UtcNow);
        first.AddAttachment("a.pdf", "application/pdf", 10);
        second.AddLabel(label);
        keep.AddAttachment("k.pdf", "application/pdf", 10);
        var repository = db.CreateMessageRepository();
        await repository.AddRangeAsync([first, second, keep], ct);
        await repository.SaveLabelsAsync(second, ct);

        await repository.DeleteRangeAsync(account.Id, [first.Id, second.Id], ct);

        await using var verifyContext = db.CreateVerifier();
        var accountContext = await verifyContext.AccountAsync(account.Id, ct);
        accountContext.Messages.Should().ContainSingle().Which.Subject.Should().Be("keepme");
        accountContext.Attachments.Should().ContainSingle().Which.FileName.Should().Be("k.pdf");
        verifyContext.Global.Labels.Should().ContainSingle();
        var links = await verifyContext.Global.Database
            .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM MessageLabels")
            .SingleAsync(ct);
        links.Should().Be(0);
        (await repository.SearchAsync("second", null, 0, 10, ct)).Should().BeEmpty();
    }

    /// <summary>
    /// Verifies a range delete with no ids does nothing.
    /// </summary>
    [Fact]
    public async Task DeleteRangeAsync_Empty_IsNoOp()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        await repository.AddAsync(Build(account, folder, 1, "keep", "b", DateTimeOffset.UtcNow), ct);

        await repository.DeleteRangeAsync(account.Id, [], ct);

        (await repository.GetByFolderAsync(account.Id, folder.Id, 0, 10, ct)).Should().ContainSingle();
    }

    /// <summary>
    /// Verifies deleting more ids than one batch removes every one of them.
    /// </summary>
    [Fact]
    public async Task DeleteRangeAsync_MoreThanOneBatch_DeletesAll()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var messages = Enumerable.Range(1, 1100)
            .Select(i => Build(account, folder, (uint)i, $"m{i}", "b", DateTimeOffset.UtcNow))
            .ToList();
        await repository.AddRangeAsync(messages, ct);

        await repository.DeleteRangeAsync(account.Id, messages.Select(m => m.Id).ToList(), ct);

        await using var verifyContext = db.CreateVerifier();
        (await verifyContext.AccountAsync(account.Id, ct)).Messages.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies the pending marker is persisted and cleared.
    /// </summary>
    [Fact]
    public async Task PendingMarker_RoundTripsThroughDatabase()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var message = Build(account, folder, 1, "s", "b", DateTimeOffset.UtcNow);
        await repository.AddAsync(message, ct);
        message.SetFlagged(true);
        await repository.SaveChangesAsync(ct);

        await using (var verifyContext = db.CreateVerifier())
        {
            var loaded = await verifyContext.Messages().GetAsync(account.Id, message.Id, ct);
            loaded!.IsFlagSyncPending.Should().BeTrue();
            loaded.MarkFlagsSynced();
            await verifyContext.Messages().SaveChangesAsync(ct);
        }

        await using var finalContext = db.CreateVerifier();
        (await finalContext.Messages().GetAsync(account.Id, message.Id, ct))!.IsFlagSyncPending.Should().BeFalse();
    }

    /// <summary>
    /// Verifies skip and take cut the page from the merged, newest-first list of several accounts.
    /// </summary>
    [Fact]
    public async Task GetUnifiedInboxAsync_ThreeAccounts_PagesThroughMergedList()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var repository = db.CreateMessageRepository();
        var now = DateTimeOffset.UtcNow;
        for (var a = 0; a < 3; a++)
        {
            var (account, inbox) = await db.SeedAccountAsync(ct);
            for (var i = 1u; i <= 3; i++)
            {
                // The times interleave the accounts: m1..m9 get ever newer times and each account holds every third one.
                await repository.AddAsync(Build(account, inbox, i, $"m{(i - 1) * 3 + a + 1}", "b", now.AddMinutes((i - 1) * 3 + a)), ct);
            }
        }

        await using var verify = db.CreateVerifier();
        var firstPage = await verify.Messages().GetUnifiedInboxAsync(0, 4, ct);
        var secondPage = await verify.Messages().GetUnifiedInboxAsync(4, 4, ct);
        var lastPage = await verify.Messages().GetUnifiedInboxAsync(8, 4, ct);

        firstPage.Select(m => m.Subject).Should().Equal("m9", "m8", "m7", "m6");
        secondPage.Select(m => m.Subject).Should().Equal("m5", "m4", "m3", "m2");
        lastPage.Select(m => m.Subject).Should().Equal("m1");
    }

    /// <summary>
    /// Verifies the label query merges and pages the labelled messages of several accounts newest first.
    /// </summary>
    [Fact]
    public async Task GetByLabelAsync_TwoAccounts_PagesThroughMergedList()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account1, inbox1) = await db.SeedAccountAsync(ct);
        var (account2, inbox2) = await db.SeedAccountAsync(ct);
        var label = Label.Create("Work", "#112233");
        db.Context.Labels.Add(label);
        await db.Context.SaveChangesAsync(ct);
        var repository = db.CreateMessageRepository();
        var now = DateTimeOffset.UtcNow;
        for (var i = 1u; i <= 4; i++)
        {
            var account = i % 2 == 0 ? account2 : account1;
            var inbox = i % 2 == 0 ? inbox2 : inbox1;
            var message = Build(account, inbox, i, $"l{i}", "b", now.AddMinutes(i));
            message.AddLabel(label);
            await repository.AddAsync(message, ct);
            await repository.SaveLabelsAsync(message, ct);
        }

        await repository.AddAsync(Build(account1, inbox1, 99, "unlabelled", "b", now.AddMinutes(50)), ct);

        await using var verify = db.CreateVerifier();
        var page = await verify.Messages().GetByLabelAsync(label.Id, 1, 2, ct);

        page.Select(m => m.Subject).Should().Equal("l3", "l2");
        page.Select(m => m.AccountId).Should().Equal(account1.Id, account2.Id);
    }

    /// <summary>
    /// Verifies two accounts keep their messages in separate databases.
    /// </summary>
    [Fact]
    public async Task AddAsync_TwoAccounts_StoresEachMessageInItsOwnDatabase()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account1, inbox1) = await db.SeedAccountAsync(ct);
        var (account2, inbox2) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        await repository.AddAsync(Build(account1, inbox1, 1, "one", "b", DateTimeOffset.UtcNow), ct);
        await repository.AddAsync(Build(account2, inbox2, 1, "two", "b", DateTimeOffset.UtcNow), ct);

        await using var verify = db.CreateVerifier();

        (await verify.AccountAsync(account1.Id, ct)).Messages.Select(m => m.Subject).Should().Equal("one");
        (await verify.AccountAsync(account2.Id, ct)).Messages.Select(m => m.Subject).Should().Equal("two");
        db.Factory.OpenAccounts.Should().BeEquivalentTo([account1.Id, account2.Id]);
    }

    /// <summary>
    /// Builds a message that carries a Message-ID header.
    /// </summary>
    /// <param name="account">The owning account.</param>
    /// <param name="folder">The containing folder.</param>
    /// <param name="uid">The IMAP UID.</param>
    /// <param name="subject">The subject.</param>
    /// <param name="messageId">The Message-ID header value.</param>
    /// <returns>The message.</returns>
    private static MailMessage BuildWithId(MailAccount account, MailFolder folder, uint uid, string subject, string? messageId)
    {
        return MailMessage.Create(
            account.Id, folder.Id, uid, subject, "Alice", "alice@example.com", "me@example.com",
            DateTimeOffset.UtcNow.AddMinutes(uid), "quarterly figures", null, messageId);
    }

    /// <summary>
    /// Verifies messages of other folders are found by Message-ID with their attachments, and the excluded folder is ignored.
    /// </summary>
    [Fact]
    public async Task FindByMessageIdsAsync_KnownAndUnknownIds_ReturnsOnlyOtherFoldersMatches()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, inbox) = await db.SeedAccountAsync(ct);
        var allMail = MailFolder.Create(account.Id, "All Mail", "All Mail", FolderRole.AllMail);
        await db.CreateFolderRepository().AddAsync(allMail, ct);
        var repository = db.CreateMessageRepository();
        var withAttachment = BuildWithId(account, inbox, 1, "one", "a@x");
        withAttachment.AddAttachment("a.pdf", "application/pdf", 7);
        await repository.AddRangeAsync([withAttachment, BuildWithId(account, inbox, 2, "two", "b@x"), BuildWithId(account, allMail, 9, "mirror", "a@x")], ct);

        await using var verifier = db.CreateVerifier();
        var found = await verifier.Messages().FindByMessageIdsAsync(account.Id, ["a@x", "b@x", "missing@x"], allMail.Id, ct);

        found.Keys.Should().BeEquivalentTo(["a@x", "b@x"]);
        found["a@x"].FolderId.Should().Be(inbox.Id);
        found["a@x"].Attachments.Should().ContainSingle().Which.FileName.Should().Be("a.pdf");
    }

    /// <summary>
    /// Verifies an empty id list is answered without touching the database.
    /// </summary>
    [Fact]
    public async Task FindByMessageIdsAsync_NoIds_ReturnsEmpty()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);

        var found = await db.CreateMessageRepository().FindByMessageIdsAsync(account.Id, [], folder.Id, ct);

        found.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies the participant condition looks at the sender and the recipients, for long and short terms alike.
    /// </summary>
    /// <param name="participants">The participant condition.</param>
    [Theory]
    [InlineData("carol")]
    [InlineData("cw")]
    [InlineData("carol corp")]
    [InlineData("CAROL@corp.com")]
    public async Task SearchAsync_Participants_MatchesSenderOrRecipients(string participants)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var now = DateTimeOffset.UtcNow;
        await repository.AddAsync(MailMessage.Create(account.Id, folder.Id, 1, "sent by", "Carol cw", "carol@corp.com", "me@x.com", now, "t"), ct);
        await repository.AddAsync(MailMessage.Create(account.Id, folder.Id, 2, "sent to", "Me", "me@x.com", "bob@x.com, carol@corp.com, cw@x.com", now.AddMinutes(-1), "t"), ct);
        await repository.AddAsync(Build(account, folder, 3, "carol@corp.com cw", "carol corp cw", now), ct);

        var result = await repository.SearchAsync(new MessageSearchCriteria { Participants = participants }, 0, 10, ct);

        result.Select(m => m.Subject).Should().Equal("sent by", "sent to");
    }

    /// <summary>
    /// Verifies a complete address matches only that whole address.
    /// </summary>
    [Fact]
    public async Task SearchAsync_ParticipantAddress_DoesNotMatchPartOfAnotherAddress()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var now = DateTimeOffset.UtcNow;
        await repository.AddAsync(MailMessage.Create(account.Id, folder.Id, 1, "longer sender", "D", "dan@x.com", "r@x.com", now, "t"), ct);
        await repository.AddAsync(MailMessage.Create(account.Id, folder.Id, 2, "longer recipient", "R", "r@x.com", "dan@x.com, an@x.com.cn", now, "t"), ct);
        await repository.AddAsync(MailMessage.Create(account.Id, folder.Id, 3, "wildcard", "R", "r@x.com", "aXn@x.com", now, "t"), ct);
        await repository.AddAsync(MailMessage.Create(account.Id, folder.Id, 4, "exact", "R", "r@x.com", "b@x.com, an@x.com", now, "t"), ct);

        var result = await repository.SearchAsync(new MessageSearchCriteria { Participants = "an@x.com" }, 0, 10, ct);
        var wildcard = await repository.SearchAsync(new MessageSearchCriteria { Participants = "a_n@x.com" }, 0, 10, ct);

        result.Should().ContainSingle().Which.Subject.Should().Be("exact");
        wildcard.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies entries separated by commas or semicolons are alternatives, combined with the other conditions and paged.
    /// </summary>
    /// <param name="separator">The separator.</param>
    [Theory]
    [InlineData(", ")]
    [InlineData(";")]
    [InlineData("，")]
    [InlineData("；")]
    public async Task SearchAsync_SeveralParticipants_MatchAnyOfThem(string separator)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var now = DateTimeOffset.UtcNow;
        await repository.AddAsync(MailMessage.Create(account.Id, folder.Id, 1, "report home", "A", "home@x.com", "r@x.com", now.AddMinutes(-2), "t"), ct);
        await repository.AddAsync(MailMessage.Create(account.Id, folder.Id, 2, "report work", "R", "r@x.com", "work@x.com", now.AddMinutes(-1), "t"), ct);
        await repository.AddAsync(MailMessage.Create(account.Id, folder.Id, 3, "lunch", "R", "r@x.com", "work@x.com", now, "t"), ct);
        await repository.AddAsync(MailMessage.Create(account.Id, folder.Id, 4, "report other", "R", "r@x.com", "else@x.com", now, "t"), ct);
        var criteria = new MessageSearchCriteria { Participants = $"home@x.com{separator}work@x.com{separator}", Subject = "report" };

        var first = await repository.SearchAsync(criteria, 0, 1, ct);
        var second = await repository.SearchAsync(criteria, 1, 5, ct);

        first.Select(m => m.Subject).Should().Equal("report work");
        second.Select(m => m.Subject).Should().Equal("report home");
    }

    /// <summary>
    /// Verifies a participant condition of separators only finds nothing instead of everything.
    /// </summary>
    [Fact]
    public async Task SearchAsync_ParticipantSeparatorsOnly_ReturnsEmpty()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        await repository.AddAsync(Build(account, folder, 1, "s", "b", DateTimeOffset.UtcNow), ct);

        var result = await repository.SearchAsync(new MessageSearchCriteria { Participants = " , ; " }, 0, 10, ct);

        result.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies the subject condition ignores the body, for indexed and short Chinese terms.
    /// </summary>
    /// <param name="subject">The subject condition.</param>
    [Theory]
    [InlineData("项目周报")]
    [InlineData("周报")]
    public async Task SearchAsync_Subject_IgnoresBodyMatches(string subject)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        await repository.AddAsync(Build(account, folder, 1, "项目周报", "正文", DateTimeOffset.UtcNow), ct);
        await repository.AddAsync(Build(account, folder, 2, "其他", "项目周报", DateTimeOffset.UtcNow), ct);

        var result = await repository.SearchAsync(new MessageSearchCriteria { Subject = subject }, 0, 10, ct);

        result.Should().ContainSingle().Which.Uid.Should().Be(1u);
    }

    /// <summary>
    /// Verifies quotes in a column condition are literal text instead of FTS syntax.
    /// </summary>
    [Fact]
    public async Task SearchAsync_ColumnConditionsWithFtsSyntax_AreLiteral()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        await repository.AddAsync(Build(account, folder, 1, "the \"final\" draft", "text", DateTimeOffset.UtcNow), ct);

        var found = await repository.SearchAsync(new MessageSearchCriteria { Subject = "\"final\"" }, 0, 10, ct);
        var none = await repository.SearchAsync(new MessageSearchCriteria { Participants = "} OR Subject : \"draft" }, 0, 10, ct);

        found.Should().ContainSingle();
        none.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies the start of the sent range is included and its end is not.
    /// </summary>
    [Fact]
    public async Task SearchAsync_SentRange_IncludesStartExcludesEnd()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var start = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.FromHours(8));
        var end = start.AddDays(2);
        await repository.AddAsync(Build(account, folder, 1, "before", "t", start.AddMilliseconds(-1)), ct);
        await repository.AddAsync(Build(account, folder, 2, "first", "t", start), ct);
        await repository.AddAsync(Build(account, folder, 3, "last", "t", end.AddMilliseconds(-1)), ct);
        await repository.AddAsync(Build(account, folder, 4, "after", "t", end), ct);

        var result = await repository.SearchAsync(new MessageSearchCriteria { SentFrom = start, SentBefore = end }, 0, 10, ct);

        result.Select(m => m.Subject).Should().Equal("last", "first");
    }

    /// <summary>
    /// Verifies the attachment, unread and starred conditions, alone and combined with a text term.
    /// </summary>
    [Fact]
    public async Task SearchAsync_StateConditions_FilterMessages()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var now = DateTimeOffset.UtcNow;
        var attached = Build(account, folder, 1, "invoice attached", "t", now.AddMinutes(-3));
        attached.AddAttachment("a.pdf", "application/pdf", 1);
        attached.SetRead(true);
        var starred = Build(account, folder, 2, "invoice starred", "t", now.AddMinutes(-2));
        starred.SetRead(true);
        starred.SetFlagged(true);
        var unread = Build(account, folder, 3, "invoice unread", "t", now.AddMinutes(-1));
        foreach (var message in (MailMessage[])[attached, starred, unread])
        {
            await repository.AddAsync(message, ct);
        }

        var withAttachments = await repository.SearchAsync(new MessageSearchCriteria { HasAttachments = true }, 0, 10, ct);
        var flagged = await repository.SearchAsync(new MessageSearchCriteria { FlaggedOnly = true, Text = "invoice" }, 0, 10, ct);
        var unreadOnly = await repository.SearchAsync(new MessageSearchCriteria { UnreadOnly = true }, 0, 10, ct);
        var none = await repository.SearchAsync(new MessageSearchCriteria { UnreadOnly = true, HasAttachments = true }, 0, 10, ct);

        withAttachments.Should().ContainSingle().Which.Attachments.Should().ContainSingle();
        flagged.Should().ContainSingle().Which.Subject.Should().Be("invoice starred");
        unreadOnly.Should().ContainSingle().Which.Subject.Should().Be("invoice unread");
        none.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies conditions of different kinds all apply and are paged.
    /// </summary>
    [Fact]
    public async Task SearchAsync_CombinedConditions_AllApplyAndPage()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var now = DateTimeOffset.UtcNow;
        await repository.AddAsync(Build(account, folder, 1, "report one", "revenue", now.AddMinutes(-3)), ct);
        await repository.AddAsync(Build(account, folder, 2, "report two", "revenue", now.AddMinutes(-2)), ct);
        await repository.AddAsync(Build(account, folder, 3, "report three", "revenue", now, "bob@example.com"), ct);
        await repository.AddAsync(Build(account, folder, 4, "lunch", "revenue", now), ct);
        var criteria = new MessageSearchCriteria { Text = "revenue", Participants = "alice@", Subject = "report" };

        var first = await repository.SearchAsync(criteria, 0, 1, ct);
        var second = await repository.SearchAsync(criteria, 1, 5, ct);

        first.Select(m => m.Subject).Should().Equal("report two");
        second.Select(m => m.Subject).Should().Equal("report one");
    }

    /// <summary>
    /// Verifies a folder search stays in the folder and lists All Mail rows that have a copy elsewhere.
    /// </summary>
    [Fact]
    public async Task SearchAsync_FolderScope_ListsOnlyThatFolderDuplicatesIncluded()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, inbox) = await db.SeedAccountAsync(ct);
        var allMail = MailFolder.Create(account.Id, "All Mail", "All Mail", FolderRole.AllMail);
        await db.CreateFolderRepository().AddAsync(allMail, ct);
        var repository = db.CreateMessageRepository();
        await repository.AddRangeAsync([BuildWithId(account, inbox, 1, "budget", "s@x"), BuildWithId(account, allMail, 1, "budget", "s@x")], ct);

        var result = await repository.SearchAsync(
            new MessageSearchCriteria { Text = "budget", AccountId = account.Id, FolderId = allMail.Id }, 0, 10, ct);

        result.Should().ContainSingle().Which.FolderId.Should().Be(allMail.Id);
    }

    /// <summary>
    /// Verifies an account and folder without any condition find nothing.
    /// </summary>
    [Fact]
    public async Task SearchAsync_ScopeWithoutConditions_ReturnsEmpty()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        await repository.AddAsync(Build(account, folder, 1, "s", "b", DateTimeOffset.UtcNow), ct);

        var result = await repository.SearchAsync(new MessageSearchCriteria { AccountId = account.Id, FolderId = folder.Id }, 0, 10, ct);

        result.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies search hides the All Mail copy of a message that also lives elsewhere, but keeps archived-only mail.
    /// </summary>
    [Fact]
    public async Task SearchAsync_MessageInInboxAndAllMail_ReturnsItOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, inbox) = await db.SeedAccountAsync(ct);
        var allMail = MailFolder.Create(account.Id, "All Mail", "All Mail", FolderRole.AllMail);
        await db.CreateFolderRepository().AddAsync(allMail, ct);
        var repository = db.CreateMessageRepository();
        await repository.AddRangeAsync(
            [
                BuildWithId(account, inbox, 1, "budget shared", "shared@x"),
                BuildWithId(account, allMail, 1, "budget shared", "shared@x"),
                BuildWithId(account, allMail, 2, "budget archived", "archived@x"),
                BuildWithId(account, allMail, 3, "budget no id", null),
            ],
            ct);

        var result = await repository.SearchAsync("budget", null, 0, 10, ct);

        result.Select(m => (m.Subject, m.FolderId)).Should().BeEquivalentTo(
            new[]
            {
                ("budget shared", inbox.Id),
                ("budget archived", allMail.Id),
                ("budget no id", allMail.Id),
            });
    }

    /// <summary>
    /// Verifies the same hiding applies to the short-term LIKE fallback.
    /// </summary>
    [Fact]
    public async Task SearchAsync_ShortTermDuplicateInAllMail_ReturnsItOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, inbox) = await db.SeedAccountAsync(ct);
        var allMail = MailFolder.Create(account.Id, "All Mail", "All Mail", FolderRole.AllMail);
        await db.CreateFolderRepository().AddAsync(allMail, ct);
        var repository = db.CreateMessageRepository();
        await repository.AddRangeAsync([BuildWithId(account, inbox, 1, "zz", "d@x"), BuildWithId(account, allMail, 4, "zz", "d@x")], ct);

        var result = await repository.SearchAsync("zz", null, 0, 10, ct);

        result.Should().ContainSingle().Which.FolderId.Should().Be(inbox.Id);
    }

    /// <summary>
    /// Verifies the folder view of All Mail itself still lists every message, duplicates included.
    /// </summary>
    [Fact]
    public async Task GetByFolderAsync_AllMailFolder_ListsDuplicatesToo()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, inbox) = await db.SeedAccountAsync(ct);
        var allMail = MailFolder.Create(account.Id, "All Mail", "All Mail", FolderRole.AllMail);
        await db.CreateFolderRepository().AddAsync(allMail, ct);
        var repository = db.CreateMessageRepository();
        await repository.AddRangeAsync([BuildWithId(account, inbox, 1, "same", "s@x"), BuildWithId(account, allMail, 1, "same", "s@x")], ct);

        var result = await repository.GetByFolderAsync(account.Id, allMail.Id, 0, 10, ct);

        result.Should().ContainSingle();
    }
}
