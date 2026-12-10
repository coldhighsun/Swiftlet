using AwesomeAssertions;
using Swiftlet.Domain.Folders;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Domain.Tests;

/// <summary>
/// Tests for <see cref="MailMessage"/> and <see cref="MailFolder"/>.
/// </summary>
public class MailMessageAndFolderTests
{
    /// <summary>
    /// Creates a message with the given body.
    /// </summary>
    /// <param name="body">The plain-text body.</param>
    /// <returns>The message.</returns>
    private static MailMessage CreateMessage(string body)
    {
        return MailMessage.Create(
            Guid.NewGuid(), Guid.NewGuid(), 1, "s", "Alice", "alice@example.com", "me@example.com", DateTimeOffset.UtcNow, body);
    }

    /// <summary>
    /// Verifies whitespace is collapsed in the preview.
    /// </summary>
    [Fact]
    public void Create_BodyWithWhitespace_CollapsesPreview()
    {
        var message = CreateMessage("  Hello\r\n\r\n   world \t again  ");

        message.Preview.Should().Be("Hello world again");
    }

    /// <summary>
    /// Verifies long bodies are truncated in the preview.
    /// </summary>
    [Fact]
    public void Create_LongBody_TruncatesPreviewTo200Characters()
    {
        var message = CreateMessage(new string('a', 1000));

        message.Preview.Should().HaveLength(200);
    }

    /// <summary>
    /// Verifies a sender address is required.
    /// </summary>
    [Fact]
    public void Create_BlankFromAddress_Throws()
    {
        var act = () => MailMessage.Create(
            Guid.NewGuid(), Guid.NewGuid(), 1, "s", "A", " ", "r", DateTimeOffset.UtcNow, "b");

        act.Should().Throw<ArgumentException>();
    }

    /// <summary>
    /// Verifies the read and flagged states can be changed.
    /// </summary>
    [Fact]
    public void SetReadAndSetFlagged_Called_UpdatesState()
    {
        var message = CreateMessage("b");

        message.SetRead(true);
        message.SetFlagged(true);

        message.IsRead.Should().BeTrue();
        message.IsFlagged.Should().BeTrue();
    }

    /// <summary>
    /// Verifies changing the read state marks the flags as pending sync.
    /// </summary>
    [Fact]
    public void SetRead_ChangedValue_MarksPending()
    {
        var message = CreateMessage("b");

        message.SetRead(true);

        message.IsFlagSyncPending.Should().BeTrue();
    }

    /// <summary>
    /// Verifies setting the same read state does not mark the flags as pending.
    /// </summary>
    [Fact]
    public void SetRead_SameValue_DoesNotMarkPending()
    {
        var message = CreateMessage("b");

        message.SetRead(false);

        message.IsFlagSyncPending.Should().BeFalse();
    }

    /// <summary>
    /// Verifies changing the flagged state marks the flags as pending sync.
    /// </summary>
    [Fact]
    public void SetFlagged_ChangedValue_MarksPending()
    {
        var message = CreateMessage("b");

        message.SetFlagged(true);

        message.IsFlagSyncPending.Should().BeTrue();
    }

    /// <summary>
    /// Verifies marking flags as synced clears the pending marker.
    /// </summary>
    [Fact]
    public void MarkFlagsSynced_ClearsPending()
    {
        var message = CreateMessage("b");
        message.SetRead(true);

        message.MarkFlagsSynced();

        message.IsFlagSyncPending.Should().BeFalse();
    }

    /// <summary>
    /// Verifies server flags are copied when nothing is pending.
    /// </summary>
    [Fact]
    public void ApplyServerFlags_NotPending_CopiesValuesAndReturnsTrue()
    {
        var message = CreateMessage("b");

        var changed = message.ApplyServerFlags(true, true);

        changed.Should().BeTrue();
        message.IsRead.Should().BeTrue();
        message.IsFlagged.Should().BeTrue();
    }

    /// <summary>
    /// Verifies applying identical server flags reports no change.
    /// </summary>
    [Fact]
    public void ApplyServerFlags_NoChange_ReturnsFalse()
    {
        var message = CreateMessage("b");

        var changed = message.ApplyServerFlags(false, false);

        changed.Should().BeFalse();
    }

    /// <summary>
    /// Verifies local pending changes win over server values.
    /// </summary>
    [Fact]
    public void ApplyServerFlags_Pending_IgnoresServerValuesAndReturnsFalse()
    {
        var message = CreateMessage("b");
        message.SetRead(true);

        var changed = message.ApplyServerFlags(false, true);

        changed.Should().BeFalse();
        message.IsRead.Should().BeTrue();
        message.IsFlagged.Should().BeFalse();
    }

    /// <summary>
    /// Verifies applying server flags does not mark the message as pending.
    /// </summary>
    [Fact]
    public void ApplyServerFlags_DoesNotMarkPending()
    {
        var message = CreateMessage("b");

        message.ApplyServerFlags(true, true);

        message.IsFlagSyncPending.Should().BeFalse();
    }

    /// <summary>
    /// Verifies a newly created message is not pending, even when created as read.
    /// </summary>
    [Fact]
    public void Create_NewMessage_IsNotPending()
    {
        var message = MailMessage.Create(
            Guid.NewGuid(), Guid.NewGuid(), 1, "s", "A", "a@example.com", "r", DateTimeOffset.UtcNow, "b", isRead: true);

        message.IsFlagSyncPending.Should().BeFalse();
    }

    /// <summary>
    /// Verifies attachments are linked to the message.
    /// </summary>
    [Fact]
    public void AddAttachment_ValidInput_LinksToMessage()
    {
        var message = CreateMessage("b");

        message.AddAttachment("a.txt", "text/plain", 10);

        message.Attachments.Should().ContainSingle().Which.MessageId.Should().Be(message.Id);
    }

    /// <summary>
    /// Verifies the first UIDVALIDITY is not treated as an invalidation.
    /// </summary>
    [Fact]
    public void UpdateUidValidity_FirstValue_ReturnsFalse()
    {
        var folder = MailFolder.Create(Guid.NewGuid(), "INBOX", "Inbox", FolderRole.Inbox);

        folder.UpdateUidValidity(1).Should().BeFalse();
    }

    /// <summary>
    /// Verifies a changed UIDVALIDITY signals invalidation while an unchanged one does not.
    /// </summary>
    [Fact]
    public void UpdateUidValidity_ChangedValue_ReturnsTrue()
    {
        var folder = MailFolder.Create(Guid.NewGuid(), "INBOX", "Inbox", FolderRole.Inbox);
        folder.UpdateUidValidity(1);

        folder.UpdateUidValidity(1).Should().BeFalse();
        folder.UpdateUidValidity(2).Should().BeTrue();
    }

    /// <summary>
    /// Verifies a new folder has to read every flag first.
    /// </summary>
    [Fact]
    public void CanPullFlagChanges_NewFolder_ReturnsFalse()
    {
        var folder = MailFolder.Create(Guid.NewGuid(), "INBOX", "Inbox", FolderRole.Inbox);

        folder.CanPullFlagChanges(DateTimeOffset.UtcNow, TimeSpan.FromHours(1)).Should().BeFalse();
    }

    /// <summary>
    /// Verifies a full pull allows changes-only pulls until the reconcile interval has passed.
    /// </summary>
    [Fact]
    public void CanPullFlagChanges_AfterFullPull_ReturnsTrueUntilIntervalPassed()
    {
        var folder = MailFolder.Create(Guid.NewGuid(), "INBOX", "Inbox", FolderRole.Inbox);
        var start = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);
        folder.RecordFlagPull(100, start, full: true);

        folder.CanPullFlagChanges(start.AddMinutes(59), TimeSpan.FromHours(1)).Should().BeTrue();
        folder.CanPullFlagChanges(start.AddHours(1), TimeSpan.FromHours(1)).Should().BeFalse();
    }

    /// <summary>
    /// Verifies a changes-only pull moves the mod-sequence but not the time of the last full pull.
    /// </summary>
    [Fact]
    public void RecordFlagPull_Incremental_KeepsReconcileTime()
    {
        var folder = MailFolder.Create(Guid.NewGuid(), "INBOX", "Inbox", FolderRole.Inbox);
        var start = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);
        folder.RecordFlagPull(100, start, full: true);

        folder.RecordFlagPull(120, start.AddMinutes(30), full: false);

        folder.HighestModSeq.Should().Be(120);
        folder.FlagsReconciledAt.Should().Be(start);
    }

    /// <summary>
    /// Verifies a server without mod-sequences never allows a changes-only pull.
    /// </summary>
    [Fact]
    public void CanPullFlagChanges_NoModSeq_ReturnsFalse()
    {
        var folder = MailFolder.Create(Guid.NewGuid(), "INBOX", "Inbox", FolderRole.Inbox);
        var start = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);
        folder.RecordFlagPull(null, start, full: true);

        folder.CanPullFlagChanges(start, TimeSpan.FromHours(1)).Should().BeFalse();
    }

    /// <summary>
    /// Verifies invalidating the reconcile forces a full pull, keeps the mod-sequence and reports whether anything changed.
    /// </summary>
    [Fact]
    public void InvalidateFlagReconcile_AfterFullPull_ForcesFullPullOnce()
    {
        var folder = MailFolder.Create(Guid.NewGuid(), "INBOX", "Inbox", FolderRole.Inbox);
        var start = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);
        folder.RecordFlagPull(100, start, full: true);

        folder.InvalidateFlagReconcile().Should().BeTrue();
        folder.InvalidateFlagReconcile().Should().BeFalse();

        folder.CanPullFlagChanges(start, TimeSpan.FromHours(1)).Should().BeFalse();
        folder.HighestModSeq.Should().Be(100);
    }

    /// <summary>
    /// Verifies a changed UIDVALIDITY forgets the mod-sequence.
    /// </summary>
    [Fact]
    public void UpdateUidValidity_Changed_ClearsFlagPullState()
    {
        var folder = MailFolder.Create(Guid.NewGuid(), "INBOX", "Inbox", FolderRole.Inbox);
        folder.UpdateUidValidity(1);
        folder.RecordFlagPull(100, DateTimeOffset.UtcNow, full: true);

        folder.UpdateUidValidity(2);

        folder.HighestModSeq.Should().BeNull();
        folder.FlagsReconciledAt.Should().BeNull();
    }

    /// <summary>
    /// Verifies a copy keeps the content and attachment order but gets its own identity, folder, UID and read state.
    /// </summary>
    [Fact]
    public void CopyToFolder_MessageWithAttachments_CopiesContentAndAttachmentsInOrder()
    {
        var accountId = Guid.NewGuid();
        var original = MailMessage.Create(
            accountId, Guid.NewGuid(), 5, "Subject", "Alice", "alice@example.com", "me@example.com",
            new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), "text body", "<p>html</p>", "id-1@example.com", isRead: false);
        original.AddAttachment("a.pdf", "application/pdf", 10);
        original.AddAttachment("b.png", "image/png", 20);
        var folderId = Guid.NewGuid();

        var copy = original.CopyToFolder(folderId, 99, isRead: true);

        copy.Id.Should().NotBe(original.Id);
        copy.AccountId.Should().Be(accountId);
        copy.FolderId.Should().Be(folderId);
        copy.Uid.Should().Be(99u);
        copy.IsRead.Should().BeTrue();
        copy.IsFlagged.Should().BeFalse();
        copy.IsFlagSyncPending.Should().BeFalse();
        copy.Subject.Should().Be("Subject");
        copy.BodyText.Should().Be("text body");
        copy.BodyHtml.Should().Be("<p>html</p>");
        copy.MessageIdHeader.Should().Be("id-1@example.com");
        copy.SentAt.Should().Be(original.SentAt);
        copy.Preview.Should().Be(original.Preview);
        copy.Attachments.Select(a => (a.Ordinal, a.FileName, a.Size)).Should().Equal((0, "a.pdf", 10L), (1, "b.png", 20L));
        copy.Attachments.Select(a => a.MessageId).Should().OnlyContain(id => id == copy.Id);
        original.Attachments.Should().HaveCount(2);
    }

    /// <summary>
    /// Verifies a second empty request never lowers the boundary of the first.
    /// </summary>
    [Fact]
    public void RequestEmpty_LowerSecondBoundary_KeepsHigherOne()
    {
        var folder = Swiftlet.Domain.Folders.MailFolder.Create(Guid.NewGuid(), "INBOX", "Inbox", Swiftlet.Domain.Folders.FolderRole.Inbox);

        folder.RequestEmpty(20);
        folder.RequestEmpty(10);

        folder.EmptyThroughUid.Should().Be(20u);
        folder.ClearEmptyRequest();
        folder.EmptyThroughUid.Should().BeNull();
    }

    /// <summary>
    /// Verifies a changed UIDVALIDITY abandons the empty request, whose UIDs no longer mean anything.
    /// </summary>
    [Fact]
    public void UpdateUidValidity_Changed_ClearsEmptyRequest()
    {
        var folder = Swiftlet.Domain.Folders.MailFolder.Create(Guid.NewGuid(), "INBOX", "Inbox", Swiftlet.Domain.Folders.FolderRole.Inbox);
        folder.UpdateUidValidity(1);
        folder.RequestEmpty(20);

        folder.UpdateUidValidity(1);
        var kept = folder.EmptyThroughUid;
        folder.UpdateUidValidity(2);

        kept.Should().Be(20u);
        folder.EmptyThroughUid.Should().BeNull();
    }

    /// <summary>
    /// Verifies marking a folder as deleted on the server drops its delete-all request and reports the change once.
    /// </summary>
    [Fact]
    public void MarkDeletedOnServer_UnmarkedFolder_MarksOnceAndDropsEmptyRequest()
    {
        var folder = Swiftlet.Domain.Folders.MailFolder.Create(Guid.NewGuid(), "[Gmail]/Important", "Important", Swiftlet.Domain.Folders.FolderRole.Other);
        folder.RequestEmpty(20);

        var first = folder.MarkDeletedOnServer();
        var second = folder.MarkDeletedOnServer();

        first.Should().BeTrue();
        second.Should().BeFalse();
        folder.IsDeletedOnServer.Should().BeTrue();
        folder.EmptyThroughUid.Should().BeNull();
    }

    /// <summary>
    /// Verifies the mark is removed once, and that unmarking a folder that is not marked changes nothing.
    /// </summary>
    [Fact]
    public void ClearDeletedOnServer_MarkedFolder_ClearsOnce()
    {
        var folder = Swiftlet.Domain.Folders.MailFolder.Create(Guid.NewGuid(), "[Gmail]/Important", "Important", Swiftlet.Domain.Folders.FolderRole.Other);
        var unmarked = folder.ClearDeletedOnServer();
        folder.MarkDeletedOnServer();

        var first = folder.ClearDeletedOnServer();
        var second = folder.ClearDeletedOnServer();

        unmarked.Should().BeFalse();
        first.Should().BeTrue();
        second.Should().BeFalse();
        folder.IsDeletedOnServer.Should().BeFalse();
    }

    /// <summary>
    /// Verifies a message made from a list row knows whether it has HTML without carrying it, and is completed by loading it.
    /// </summary>
    [Fact]
    public void FromListRow_HtmlLeftOut_KnowsItExistsUntilLoaded()
    {
        var row = new MessageListRow
        {
            Id = Guid.NewGuid(),
            AccountId = Guid.NewGuid(),
            FolderId = Guid.NewGuid(),
            Uid = 7,
            Subject = "Hi",
            FromName = "Alice",
            FromAddress = "a@example.com",
            Recipients = "me@example.com",
            SentAt = DateTimeOffset.UnixEpoch,
            BodyText = "text",
            Preview = "text",
            IsRead = true,
            IsFlagged = false,
            IsFlagSyncPending = false,
            IsDeletePending = false,
            HasHtml = true,
            Attachments = [],
        };

        var message = MailMessage.FromListRow(row);

        message.Id.Should().Be(row.Id);
        message.HasHtml.Should().BeTrue();
        message.IsBodyHtmlLoaded.Should().BeFalse();
        message.BodyHtml.Should().BeNull();

        message.LoadBodyHtml("<p>x</p>");

        message.IsBodyHtmlLoaded.Should().BeTrue();
        message.BodyHtml.Should().Be("<p>x</p>");
        message.HasHtml.Should().BeTrue();
    }

    /// <summary>
    /// Verifies a loaded message without HTML, or with blank HTML, reports none.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void HasHtml_NoOrBlankHtml_IsFalse(string? html)
    {
        var message = MailMessage.Create(Guid.NewGuid(), Guid.NewGuid(), 1, "s", "n", "a@example.com", "r", DateTimeOffset.UnixEpoch, "t", html);

        message.HasHtml.Should().BeFalse();
        message.IsBodyHtmlLoaded.Should().BeTrue();
    }
}
