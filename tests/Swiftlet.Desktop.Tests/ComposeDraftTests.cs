using AwesomeAssertions;
using Mediator;
using Swiftlet.Application.Abstractions;
using Swiftlet.Application.Sending;
using Swiftlet.Desktop.Services;
using Swiftlet.Desktop.ViewModels.Compose;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests for saving drafts of a message being written and for attaching dropped files.
/// </summary>
public class ComposeDraftTests
{
    /// <summary>
    /// The reference the fake server answers with.
    /// </summary>
    private static readonly DraftReference First = new("Drafts", 7, 1);

    /// <summary>
    /// Creates a compose view model for a new message, with a dispatcher that stores drafts.
    /// </summary>
    /// <param name="dispatcher">The dispatcher; its draft handlers are registered here.</param>
    /// <param name="dialogs">The dialogs; optional.</param>
    /// <returns>The view model.</returns>
    private static ComposeViewModel CreateCompose(FakeDispatcher dispatcher, FakeDialogService? dialogs = null)
    {
        var answers = 0;
        dispatcher.On<SaveDraftCommand>(_ => First with { Uid = (uint)(++answers) });
        dispatcher.On<DiscardDraftCommand>(_ => Unit.Value);
        var account = TestData.Account();
        return new ComposeViewModel(
            dispatcher,
            dialogs ?? new FakeDialogService(),
            TestLocalizer.English(),
            [account],
            new ComposeRequest(ComposeMode.New, account.Id, string.Empty, string.Empty, string.Empty, null));
    }

    /// <summary>
    /// Verifies a window nobody typed in saves no draft.
    /// </summary>
    [Fact]
    public async Task AutoSaveDraftAsync_NothingTyped_SavesNothing()
    {
        var dispatcher = new FakeDispatcher();
        var viewModel = CreateCompose(dispatcher);

        await viewModel.AutoSaveDraftAsync();

        dispatcher.Sent<SaveDraftCommand>().Should().BeEmpty();
        viewModel.HasUnsavedDraft.Should().BeFalse();
    }

    /// <summary>
    /// Verifies a draft without recipients is saved once something is typed.
    /// </summary>
    [Fact]
    public async Task AutoSaveDraftAsync_SubjectTyped_SavesDraftWithoutRecipients()
    {
        var dispatcher = new FakeDispatcher();
        var viewModel = CreateCompose(dispatcher);
        viewModel.Subject = "Plans";

        viewModel.HasUnsavedDraft.Should().BeTrue();
        await viewModel.AutoSaveDraftAsync();

        var saved = dispatcher.Sent<SaveDraftCommand>().Should().ContainSingle().Subject;
        saved.Message.Subject.Should().Be("Plans");
        saved.Message.To.Should().BeEmpty();
        saved.Previous.Should().BeNull();
        viewModel.HasUnsavedDraft.Should().BeFalse();
        viewModel.HasSavedDraft.Should().BeTrue();
        viewModel.DraftStatus.Should().NotBeEmpty();
    }

    /// <summary>
    /// Verifies an unchanged message is saved once, and a later change replaces the earlier draft.
    /// </summary>
    [Fact]
    public async Task AutoSaveDraftAsync_ChangedAgain_ReplacesTheEarlierDraft()
    {
        var dispatcher = new FakeDispatcher();
        var viewModel = CreateCompose(dispatcher);
        viewModel.Body = "one";
        await viewModel.AutoSaveDraftAsync();
        await viewModel.AutoSaveDraftAsync();
        viewModel.Body = "one two";

        await viewModel.AutoSaveDraftAsync();

        var saves = dispatcher.Sent<SaveDraftCommand>();
        saves.Should().HaveCount(2);
        saves[1].Previous.Should().Be(First with { Uid = 1 });
    }

    /// <summary>
    /// Verifies a server without a Drafts folder switches saving off without bothering the user.
    /// </summary>
    [Fact]
    public async Task AutoSaveDraftAsync_NoDraftsFolder_StopsTrying()
    {
        var dispatcher = new FakeDispatcher();
        var viewModel = CreateCompose(dispatcher);
        dispatcher.On<SaveDraftCommand>(_ => null);
        viewModel.Body = "one";
        await viewModel.AutoSaveDraftAsync();
        viewModel.Body = "two";

        await viewModel.AutoSaveDraftAsync();

        dispatcher.Sent<SaveDraftCommand>().Should().ContainSingle();
        viewModel.HasUnsavedDraft.Should().BeFalse();
        viewModel.ErrorMessage.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies a failed automatic save is silent, and a failed save on closing is reported to the caller.
    /// </summary>
    [Fact]
    public async Task FlushDraftAsync_SaveFails_ReturnsFalseAndKeepsTheContentUnsaved()
    {
        var dispatcher = new FakeDispatcher();
        var viewModel = CreateCompose(dispatcher);
        dispatcher.On<SaveDraftCommand>(_ => throw new InvalidOperationException("offline"));
        viewModel.Body = "text";

        await viewModel.AutoSaveDraftAsync();
        var flushed = await viewModel.FlushDraftAsync();

        flushed.Should().BeFalse();
        viewModel.HasUnsavedDraft.Should().BeTrue();
        viewModel.ErrorMessage.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies closing saves what changed since the last save.
    /// </summary>
    [Fact]
    public async Task FlushDraftAsync_ChangedSinceLastSave_SavesIt()
    {
        var dispatcher = new FakeDispatcher();
        var viewModel = CreateCompose(dispatcher);
        viewModel.To = "a@x.com";

        var flushed = await viewModel.FlushDraftAsync();

        flushed.Should().BeTrue();
        dispatcher.Sent<SaveDraftCommand>().Should().ContainSingle().Which.Message.To.Should().Equal("a@x.com");
        viewModel.HasUnsavedDraft.Should().BeFalse();
    }

    /// <summary>
    /// Verifies a sent message takes its saved draft away.
    /// </summary>
    [Fact]
    public async Task SendCommand_AfterDraftWasSaved_DeletesTheDraft()
    {
        var dispatcher = new FakeDispatcher();
        var viewModel = CreateCompose(dispatcher);
        dispatcher.On<SendMessageCommand>(_ => Unit.Value);
        viewModel.To = "a@x.com";
        await viewModel.AutoSaveDraftAsync();

        await viewModel.SendCommand.ExecuteAsync(null);

        dispatcher.Sent<DiscardDraftCommand>().Should().ContainSingle().Which.Draft.Should().Be(First with { Uid = 1 });
        viewModel.HasUnsavedDraft.Should().BeFalse();
    }

    /// <summary>
    /// Verifies discarding asks first, then deletes the draft and closes without saving.
    /// </summary>
    [Fact]
    public async Task DiscardCommand_Confirmed_DeletesTheDraftAndCloses()
    {
        var dispatcher = new FakeDispatcher();
        var dialogs = new FakeDialogService { ConfirmResult = true };
        var viewModel = CreateCompose(dispatcher, dialogs);
        bool? closed = null;
        viewModel.CloseRequested += (_, sent) => closed = sent;
        viewModel.Body = "text";
        await viewModel.AutoSaveDraftAsync();

        await viewModel.DiscardCommand.ExecuteAsync(null);

        dispatcher.Sent<DiscardDraftCommand>().Should().ContainSingle();
        closed.Should().BeFalse();
        viewModel.HasUnsavedDraft.Should().BeFalse();
    }

    /// <summary>
    /// Verifies declining the question keeps the window and the draft.
    /// </summary>
    [Fact]
    public async Task DiscardCommand_Declined_ChangesNothing()
    {
        var dispatcher = new FakeDispatcher();
        var dialogs = new FakeDialogService { ConfirmResult = false };
        var viewModel = CreateCompose(dispatcher, dialogs);
        var closed = false;
        viewModel.CloseRequested += (_, _) => closed = true;
        viewModel.Body = "text";
        await viewModel.AutoSaveDraftAsync();

        await viewModel.DiscardCommand.ExecuteAsync(null);

        dispatcher.Sent<DiscardDraftCommand>().Should().BeEmpty();
        closed.Should().BeFalse();
        viewModel.HasSavedDraft.Should().BeTrue();
    }

    /// <summary>
    /// Verifies dropped files are attached once, and folders, missing files and items without a path are refused.
    /// </summary>
    [Fact]
    public async Task AddAttachmentPaths_MixedItems_AttachesOnlyNewFilesAndReportsTheRest()
    {
        var viewModel = CreateCompose(new FakeDispatcher());
        var file = Path.Combine(Path.GetTempPath(), $"swiftlet-drop-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(file, "x", TestContext.Current.CancellationToken);
        try
        {
            var refused = viewModel.AddAttachmentPaths(
                [file, file, Path.GetTempPath(), Path.Combine(Path.GetTempPath(), "swiftlet-gone.txt"), null]);

            refused.Should().Be(3);
            viewModel.Attachments.Should().ContainSingle().Which.Path.Should().Be(file);
            viewModel.ErrorMessage.Should().Contain("3");
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>
    /// Verifies text typed only in the HTML editor is saved when the window closes, although no other field changed.
    /// </summary>
    [Fact]
    public async Task FlushDraftAsync_OnlyHtmlEditorChanged_SavesIt()
    {
        var dispatcher = new FakeDispatcher();
        var viewModel = CreateCompose(dispatcher);
        viewModel.FormatAsHtml = true;
        viewModel.ReadEditorAsync = () => Task.FromResult<HtmlEditorContent?>(new HtmlEditorContent("<b>typed</b>", "typed"));

        viewModel.HasUnsavedDraft.Should().BeTrue("the editor cannot be read synchronously, so closing always asks it");
        await viewModel.FlushDraftAsync();

        dispatcher.Sent<SaveDraftCommand>().Should().ContainSingle().Which.Message.TextBody.Should().Be("typed");
    }

    /// <summary>
    /// Verifies the editor is read once before the window closes and the background save does not ask it again.
    /// </summary>
    [Fact]
    public async Task FlushDraftInBackgroundAsync_AfterPrepareClose_UsesCapturedEditorContent()
    {
        var dispatcher = new FakeDispatcher();
        var viewModel = CreateCompose(dispatcher);
        viewModel.FormatAsHtml = true;
        var reads = 0;
        viewModel.ReadEditorAsync = () =>
        {
            reads++;
            return Task.FromResult<HtmlEditorContent?>(new HtmlEditorContent("<b>typed</b>", "typed"));
        };
        var completed = 0;
        viewModel.DraftFlushCompleted += (_, saved) => completed += saved ? 1 : 0;

        var prepared = await viewModel.PrepareCloseAsync();
        await viewModel.FlushDraftInBackgroundAsync();

        prepared.Should().BeTrue();
        reads.Should().Be(1);
        completed.Should().Be(1);
        dispatcher.Sent<SaveDraftCommand>().Should().ContainSingle().Which.Message.TextBody.Should().Be("typed");
    }

    /// <summary>
    /// Verifies a failing background save does not throw and still reports completion.
    /// </summary>
    [Fact]
    public async Task FlushDraftInBackgroundAsync_SaveFails_DoesNotThrowAndCompletes()
    {
        var dispatcher = new FakeDispatcher();
        var viewModel = CreateCompose(dispatcher);
        dispatcher.On<SaveDraftCommand>(_ => throw new InvalidOperationException("offline"));
        viewModel.Body = "text";
        bool? saved = null;
        viewModel.DraftFlushCompleted += (_, result) => saved = result;

        await viewModel.FlushDraftInBackgroundAsync();

        saved.Should().BeFalse();
        viewModel.BackgroundFlush.Should().NotBeNull();
    }

    /// <summary>
    /// Verifies an editor that cannot be read stops the window from closing quietly.
    /// </summary>
    [Fact]
    public async Task PrepareCloseAsync_EditorThrows_ReturnsFalse()
    {
        var viewModel = CreateCompose(new FakeDispatcher());
        viewModel.FormatAsHtml = true;
        viewModel.ReadEditorAsync = () => throw new InvalidOperationException("gone");

        var prepared = await viewModel.PrepareCloseAsync();

        prepared.Should().BeFalse();
    }

    /// <summary>
    /// Verifies a background save that waited for the gate while the message was discarded stores nothing.
    /// </summary>
    [Fact]
    public async Task FlushDraftAsync_DiscardedWhileWaiting_SavesNothing()
    {
        var dispatcher = new FakeDispatcher();
        var dialogs = new FakeDialogService();
        var viewModel = CreateCompose(dispatcher, dialogs);
        viewModel.Body = "text";
        dialogs.ConfirmResult = true;

        await viewModel.DiscardCommand.ExecuteAsync(null);
        await viewModel.FlushDraftAsync();

        dispatcher.Sent<SaveDraftCommand>().Should().BeEmpty();
    }

    /// <summary>
    /// Verifies switching an untouched message to HTML, with the editor holding the same text, saves nothing.
    /// </summary>
    [Fact]
    public async Task FlushDraftAsync_UntouchedMessageInHtml_SavesNothing()
    {
        var dispatcher = new FakeDispatcher();
        var account = TestData.Account();
        dispatcher.On<SaveDraftCommand>(_ => First);
        var viewModel = new ComposeViewModel(
            dispatcher,
            new FakeDialogService(),
            TestLocalizer.English(),
            [account],
            new ComposeRequest(ComposeMode.Reply, account.Id, "a@x.com", "Re: Hi", "\n\n> quoted", "<1@x>"));
        viewModel.FormatAsHtml = true;
        viewModel.ReadEditorAsync = () => Task.FromResult<HtmlEditorContent?>(
            new HtmlEditorContent(PlainTextHtml.FromPlainText(viewModel.Body), viewModel.Body));

        await viewModel.FlushDraftAsync();

        dispatcher.Sent<SaveDraftCommand>().Should().BeEmpty();
    }

    /// <summary>
    /// Verifies switching the sender after a save writes the draft under the new account and removes the old one from the
    /// account it was saved for.
    /// </summary>
    [Fact]
    public async Task AutoSaveDraftAsync_SenderSwitched_MovesTheDraftToTheNewAccount()
    {
        var dispatcher = new FakeDispatcher();
        var first = TestData.Account("a@example.com");
        var second = TestData.Account("b@example.com");
        var answers = 0;
        dispatcher.On<SaveDraftCommand>(_ => First with { Uid = (uint)(++answers) });
        dispatcher.On<DiscardDraftCommand>(_ => Unit.Value);
        var viewModel = new ComposeViewModel(
            dispatcher,
            new FakeDialogService(),
            TestLocalizer.English(),
            [first, second],
            new ComposeRequest(ComposeMode.New, first.Id, string.Empty, string.Empty, string.Empty, null));
        viewModel.Body = "text";
        await viewModel.AutoSaveDraftAsync();

        viewModel.SelectedAccount = second;
        await viewModel.AutoSaveDraftAsync();

        var saves = dispatcher.Sent<SaveDraftCommand>();
        saves[1].AccountId.Should().Be(second.Id);
        saves[1].Previous.Should().BeNull("the old version belongs to the other account");
        var discard = dispatcher.Sent<DiscardDraftCommand>().Should().ContainSingle().Subject;
        discard.AccountId.Should().Be(first.Id);
        discard.Draft.Uid.Should().Be(1);
    }

    /// <summary>
    /// Verifies the draft is removed from the account it was saved for when the message is discarded after a sender switch.
    /// </summary>
    [Fact]
    public async Task DiscardCommand_SenderSwitchedWithoutSaving_DeletesFromTheOriginalAccount()
    {
        var dispatcher = new FakeDispatcher();
        var first = TestData.Account("a@example.com");
        var second = TestData.Account("b@example.com");
        dispatcher.On<SaveDraftCommand>(_ => First);
        dispatcher.On<DiscardDraftCommand>(_ => Unit.Value);
        var viewModel = new ComposeViewModel(
            dispatcher,
            new FakeDialogService { ConfirmResult = true },
            TestLocalizer.English(),
            [first, second],
            new ComposeRequest(ComposeMode.New, first.Id, string.Empty, string.Empty, string.Empty, null));
        viewModel.Body = "text";
        await viewModel.AutoSaveDraftAsync();
        viewModel.SelectedAccount = second;

        await viewModel.DiscardCommand.ExecuteAsync(null);

        dispatcher.Sent<DiscardDraftCommand>().Should().ContainSingle().Which.AccountId.Should().Be(first.Id);
    }

    /// <summary>
    /// Verifies a save that is running when the message is discarded does not leave its newer draft behind.
    /// </summary>
    [Fact]
    public async Task DiscardCommand_SaveInProgress_DeletesTheNewestVersion()
    {
        var dispatcher = new FakeDispatcher();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var viewModel = CreateCompose(dispatcher, new FakeDialogService { ConfirmResult = true });
        viewModel.Body = "one";
        await viewModel.AutoSaveDraftAsync();
        dispatcher.On<SaveDraftCommand>(_ =>
        {
            started.Set();
            release.Wait(TestContext.Current.CancellationToken);
            return First with { Uid = 99 };
        });
        viewModel.Body = "two";
        var saving = Task.Run(() => viewModel.AutoSaveDraftAsync(), TestContext.Current.CancellationToken);
        started.Wait(TestContext.Current.CancellationToken);

        var discarding = viewModel.DiscardCommand.ExecuteAsync(null);
        release.Set();
        await Task.WhenAll(saving, discarding);

        dispatcher.Sent<DiscardDraftCommand>().Should().Contain(c => c.Draft.Uid == 99);
    }

    /// <summary>
    /// Verifies emptying every field after a draft was saved removes that draft.
    /// </summary>
    [Fact]
    public async Task AutoSaveDraftAsync_EverythingDeletedAfterSave_RemovesTheStoredDraft()
    {
        var dispatcher = new FakeDispatcher();
        var viewModel = CreateCompose(dispatcher);
        viewModel.Body = "text";
        await viewModel.AutoSaveDraftAsync();
        viewModel.Body = string.Empty;

        await viewModel.AutoSaveDraftAsync();

        dispatcher.Sent<DiscardDraftCommand>().Should().ContainSingle();
        viewModel.HasSavedDraft.Should().BeFalse();
        dispatcher.Sent<SaveDraftCommand>().Should().ContainSingle();
    }

    /// <summary>
    /// Verifies a file changed on disk since the last save counts as a change.
    /// </summary>
    [Fact]
    public async Task AutoSaveDraftAsync_AttachedFileChanged_SavesAgain()
    {
        var file = Path.Combine(Path.GetTempPath(), $"swiftlet-snap-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(file, "one", TestContext.Current.CancellationToken);
        try
        {
            var dispatcher = new FakeDispatcher();
            var viewModel = CreateCompose(dispatcher);
            viewModel.AddAttachmentPaths([file]);
            await viewModel.AutoSaveDraftAsync();

            await File.WriteAllTextAsync(file, "one and more", TestContext.Current.CancellationToken);
            await viewModel.AutoSaveDraftAsync();

            dispatcher.Sent<SaveDraftCommand>().Should().HaveCount(2);
        }
        finally
        {
            File.Delete(file);
        }
    }
}
