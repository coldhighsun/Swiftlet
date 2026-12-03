using AwesomeAssertions;
using Swiftlet.Application.Abstractions;
using Swiftlet.Application.Sending;

namespace Swiftlet.Infrastructure.Tests;

/// <summary>
/// Tests for saving and deleting drafts.
/// </summary>
public class DraftCommandTests
{
    /// <summary>
    /// Verifies saving passes the message and the draft to replace on to the sender, and returns the new reference.
    /// </summary>
    [Fact]
    public async Task SaveDraft_Account_PassesMessageAndPreviousToSender()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var repository = db.CreateAccountRepository();
        var account = TestData.Account("me@example.com");
        await repository.AddAsync(account, ct);
        var sender = new RecordingMailSender { DraftAnswer = new DraftReference("Drafts", 3, 9) };
        var handler = new SaveDraftCommandHandler(repository, sender, db.CreateLocalDraftRepository());
        var previous = new DraftReference("Drafts", 3, 8);
        var message = new OutgoingMessage { Subject = "Plans" };

        var reference = await handler.Handle(new SaveDraftCommand(account.Id, message, previous), ct);

        reference.Should().Be(new DraftReference("Drafts", 3, 9));
        var saved = sender.Drafts.Should().ContainSingle().Subject;
        saved.Account.Id.Should().Be(account.Id);
        saved.Message.Should().BeSameAs(message);
        saved.Previous.Should().Be(previous);
    }

    /// <summary>
    /// Verifies a server without a Drafts folder makes the draft go to the local store, and later saves replace it there.
    /// </summary>
    [Fact]
    public async Task SaveDraft_NoDraftsFolder_KeepsTheDraftLocallyAndReplacesIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var repository = db.CreateAccountRepository();
        var account = TestData.Account("me@example.com");
        await repository.AddAsync(account, ct);
        var sender = new RecordingMailSender { DraftAnswer = null };
        var local = db.CreateLocalDraftRepository();
        var handler = new SaveDraftCommandHandler(repository, sender, local);
        var message = new OutgoingMessage
        {
            To = ["bob@example.com"],
            Subject = "Plans",
            TextBody = "one",
            Attachments = [new OutgoingAttachment("a.txt", "text/plain", new byte[] { 1, 2 })],
        };

        var first = await handler.Handle(new SaveDraftCommand(account.Id, message, null), ct);
        var second = await handler.Handle(
            new SaveDraftCommand(account.Id, new OutgoingMessage { To = ["bob@example.com"], Subject = "Plans 2" }, first), ct);

        first!.LocalId.Should().NotBeNull();
        second!.LocalId.Should().Be(first.LocalId);
        var summaries = await local.GetByAccountAsync(account.Id, ct);
        summaries.Should().ContainSingle().Which.Subject.Should().Be("Plans 2");
        summaries[0].Recipients.Should().Be("bob@example.com");
        sender.Drafts.Should().ContainSingle("a draft that lives locally is not offered to the server again");
        (await local.CountByAccountAsync(ct)).Should().ContainKey(account.Id).WhoseValue.Should().Be(1);
    }

    /// <summary>
    /// Verifies the list data of a local draft: a preview of the text and whether it has attachments.
    /// </summary>
    [Fact]
    public async Task SaveDraft_LocalDraft_StoresPreviewAndAttachmentFlag()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var repository = db.CreateAccountRepository();
        var account = TestData.Account("me@example.com");
        await repository.AddAsync(account, ct);
        var local = db.CreateLocalDraftRepository();
        var handler = new SaveDraftCommandHandler(repository, new RecordingMailSender { DraftAnswer = null }, local);
        var message = new OutgoingMessage
        {
            Subject = "Plans",
            TextBody = "Hello\r\n\r\n   there,   friend",
            Attachments = [new OutgoingAttachment("a.txt", "text/plain", new byte[] { 1 })],
        };

        await handler.Handle(new SaveDraftCommand(account.Id, message, null), ct);

        var summary = (await local.GetByAccountAsync(account.Id, ct)).Single();
        summary.Preview.Should().Be("Hello there, friend");
        summary.HasAttachments.Should().BeTrue();
    }

    /// <summary>
    /// Verifies the preview is cut at 120 characters.
    /// </summary>
    [Fact]
    public void PreviewOf_LongText_IsCutAt120Characters()
    {
        var preview = SaveDraftCommandHandler.PreviewOf(new string('a', 500));

        preview.Should().HaveLength(120);
        SaveDraftCommandHandler.PreviewOf("  \r\n ").Should().BeEmpty();
    }

    /// <summary>
    /// Verifies a stored message comes back with its recipients, text and attachments.
    /// </summary>
    [Fact]
    public async Task GetLocalDraft_StoredMessage_RoundTrips()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var repository = db.CreateAccountRepository();
        var account = TestData.Account("me@example.com");
        await repository.AddAsync(account, ct);
        var local = db.CreateLocalDraftRepository();
        var handler = new SaveDraftCommandHandler(repository, new RecordingMailSender { DraftAnswer = null }, local);
        var message = new OutgoingMessage
        {
            To = ["bob@example.com"],
            Cc = ["c@example.com"],
            Subject = "Plans",
            TextBody = "text",
            HtmlBody = "<p>text</p>",
            InReplyTo = "orig@example.com",
            Attachments = [new OutgoingAttachment("a.txt", "text/plain", new byte[] { 1, 2 })],
        };
        var reference = await handler.Handle(new SaveDraftCommand(account.Id, message, null), ct);

        var content = await new GetLocalDraftQueryHandler(local).Handle(new GetLocalDraftQuery(reference!.LocalId!.Value), ct);

        content.Should().NotBeNull();
        content!.AccountId.Should().Be(account.Id);
        content.Message.To.Should().Equal("bob@example.com");
        content.Message.Cc.Should().Equal("c@example.com");
        content.Message.HtmlBody.Should().Be("<p>text</p>");
        content.Message.InReplyTo.Should().Be("orig@example.com");
        content.Message.Attachments.Should().ContainSingle().Which.Content.ToArray().Should().Equal(1, 2);
    }

    /// <summary>
    /// Verifies discarding a local draft deletes it without touching the server, and an unknown draft is not an error.
    /// </summary>
    [Fact]
    public async Task DiscardDraft_LocalDraft_DeletesItWithoutTheServer()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var repository = db.CreateAccountRepository();
        var account = TestData.Account("me@example.com");
        await repository.AddAsync(account, ct);
        var local = db.CreateLocalDraftRepository();
        var sender = new RecordingMailSender { DraftAnswer = null };
        var reference = await new SaveDraftCommandHandler(repository, sender, local)
            .Handle(new SaveDraftCommand(account.Id, new OutgoingMessage { Subject = "x" }, null), ct);
        var handler = new DiscardDraftCommandHandler(repository, sender, local);

        await handler.Handle(new DiscardDraftCommand(account.Id, reference!), ct);
        await handler.Handle(new DiscardDraftCommand(account.Id, reference!), ct);

        (await local.GetByAccountAsync(account.Id, ct)).Should().BeEmpty();
        sender.Discarded.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies an unknown account is refused.
    /// </summary>
    [Fact]
    public async Task SaveDraft_UnknownAccount_Throws()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var handler = new SaveDraftCommandHandler(db.CreateAccountRepository(), new RecordingMailSender(), db.CreateLocalDraftRepository());

        var act = async () => await handler.Handle(new SaveDraftCommand(Guid.NewGuid(), new OutgoingMessage(), null), ct);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    /// <summary>
    /// Verifies discarding hands the draft to the sender for deletion.
    /// </summary>
    [Fact]
    public async Task DiscardDraft_Account_DeletesTheDraft()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var repository = db.CreateAccountRepository();
        var account = TestData.Account("me@example.com");
        await repository.AddAsync(account, ct);
        var sender = new RecordingMailSender();
        var handler = new DiscardDraftCommandHandler(repository, sender, db.CreateLocalDraftRepository());
        var draft = new DraftReference("Drafts", 3, 8);

        await handler.Handle(new DiscardDraftCommand(account.Id, draft), ct);

        sender.Discarded.Should().Equal(draft);
    }

    /// <summary>
    /// Verifies a draft that cannot be found again is not offered for replacement.
    /// </summary>
    [Fact]
    public void CanReplace_ZeroUid_IsFalse()
    {
        new DraftReference("Drafts", 3, 0).CanReplace.Should().BeFalse();
        new DraftReference("Drafts", 3, 1).CanReplace.Should().BeTrue();
    }
}
