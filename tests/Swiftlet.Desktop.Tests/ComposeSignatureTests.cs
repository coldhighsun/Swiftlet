using AwesomeAssertions;
using Mediator;
using Swiftlet.Application.Abstractions;
using Swiftlet.Application.Ai;
using Swiftlet.Application.Sending;
using Swiftlet.Desktop.Services;
using Swiftlet.Desktop.ViewModels.Ai;
using Swiftlet.Desktop.ViewModels.Compose;
using Swiftlet.Domain.Accounts;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests for the signature of an account in the compose window.
/// </summary>
public class ComposeSignatureTests
{
    /// <summary>
    /// The signature block of the sample account.
    /// </summary>
    private const string Block = "-- \nBest,\nMe";

    /// <summary>
    /// The quote of the reply under test.
    /// </summary>
    private const string Quote = "On Monday, Alice wrote:\n> hello";

    /// <summary>
    /// Creates an account with a signature.
    /// </summary>
    /// <param name="email">The address.</param>
    /// <param name="signature">The signature; <see langword="null"/> for none.</param>
    /// <returns>The account.</returns>
    private static MailAccount Account(string email, string? signature)
    {
        var account = TestData.Account(email);
        account.ChangeSignature(signature);
        return account;
    }

    /// <summary>
    /// Creates a compose view model.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="accounts">The accounts; the first one sends.</param>
    /// <returns>The view model.</returns>
    private static ComposeViewModel Create(ComposeRequest request, params MailAccount[] accounts)
    {
        return new ComposeViewModel(new FakeDispatcher(), new FakeDialogService(), TestLocalizer.English(), accounts, request);
    }

    /// <summary>
    /// Creates a request for a new message.
    /// </summary>
    /// <param name="account">The sending account.</param>
    /// <returns>The request.</returns>
    private static ComposeRequest NewMessage(MailAccount account)
    {
        return new ComposeRequest(ComposeMode.New, account.Id, string.Empty, string.Empty, string.Empty, null);
    }

    /// <summary>
    /// Creates a request for a reply to a message.
    /// </summary>
    /// <param name="account">The sending account.</param>
    /// <returns>The request.</returns>
    private static ComposeRequest Reply(MailAccount account)
    {
        return new ComposeRequest(ComposeMode.Reply, account.Id, "a@example.com", "Re: Hi", "\n\n" + Quote, null, Quote);
    }

    /// <summary>
    /// Verifies a new message gets the signature after room to type.
    /// </summary>
    [Fact]
    public void Constructor_NewMessageWithSignature_BodyHoldsSignatureAndIsNotUnsaved()
    {
        var account = Account("me@example.com", "Best,\nMe");

        var viewModel = Create(NewMessage(account), account);

        viewModel.Body.Should().Be("\n\n" + Block);
        viewModel.HasUnsavedDraft.Should().BeFalse();
    }

    /// <summary>
    /// Verifies an account without a signature leaves the body alone.
    /// </summary>
    [Fact]
    public void Constructor_AccountWithoutSignature_BodyStaysEmpty()
    {
        var account = Account("me@example.com", null);

        var viewModel = Create(NewMessage(account), account);

        viewModel.Body.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies a reply has the signature between the typing room and the quote.
    /// </summary>
    [Fact]
    public void Constructor_Reply_PutsSignatureAboveQuote()
    {
        var account = Account("me@example.com", "Best,\nMe");

        var viewModel = Create(Reply(account), account);

        viewModel.Body.Should().Be($"\n\n{Block}\n\n{Quote}");
        viewModel.HasUnsavedDraft.Should().BeFalse();
    }

    /// <summary>
    /// Verifies a forward gets the signature above the forwarded text too.
    /// </summary>
    [Fact]
    public void Constructor_Forward_PutsSignatureAboveForwardedText()
    {
        var account = Account("me@example.com", "Me");
        var request = new ComposeRequest(ComposeMode.Forward, account.Id, string.Empty, "Fwd: Hi", "\n\n" + Quote, null, Quote);

        var viewModel = Create(request, account);

        viewModel.Body.Should().Be($"\n\n-- \nMe\n\n{Quote}");
    }

    /// <summary>
    /// Verifies switching the sender swaps an untouched signature and keeps what the user typed.
    /// </summary>
    [Fact]
    public void SelectedAccount_Changed_SwapsUntouchedSignature()
    {
        var first = Account("a@example.com", "First");
        var second = Account("b@example.com", "Second");
        var viewModel = Create(Reply(first), first, second);
        viewModel.Body = $"Thanks!\n\n-- \nFirst\n\n{Quote}";

        viewModel.SelectedAccount = second;

        viewModel.Body.Should().Be($"Thanks!\n\n-- \nSecond\n\n{Quote}");
    }

    /// <summary>
    /// Verifies switching to an account without a signature removes the old one.
    /// </summary>
    [Fact]
    public void SelectedAccount_ChangedToAccountWithoutSignature_RemovesSignature()
    {
        var first = Account("a@example.com", "First");
        var second = Account("b@example.com", null);
        var viewModel = Create(NewMessage(first), first, second);

        viewModel.SelectedAccount = second;

        viewModel.Body.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies a signature the user edited is not replaced when the sender changes.
    /// </summary>
    [Fact]
    public void SelectedAccount_ChangedAfterSignatureWasEdited_KeepsBody()
    {
        var first = Account("a@example.com", "First");
        var second = Account("b@example.com", "Second");
        var viewModel = Create(NewMessage(first), first, second);
        viewModel.Body = "Hello\n\n-- \nFirst (edited)";

        viewModel.SelectedAccount = second;

        viewModel.Body.Should().Be("Hello\n\n-- \nFirst (edited)");
    }

    /// <summary>
    /// Verifies a signature the user deleted does not come back when the sender changes.
    /// </summary>
    [Fact]
    public void SelectedAccount_ChangedAfterSignatureWasDeleted_DoesNotAddIt()
    {
        var first = Account("a@example.com", "First");
        var second = Account("b@example.com", "Second");
        var viewModel = Create(NewMessage(first), first, second);
        viewModel.Body = "Hello";

        viewModel.SelectedAccount = second;

        viewModel.Body.Should().Be("Hello");
    }

    /// <summary>
    /// Verifies the split cuts the signature block off the user's text and joins it back unchanged.
    /// </summary>
    [Fact]
    public void Split_BodyWithSignature_SeparatesSignatureAndJoinsItBack()
    {
        var body = $"Thanks!\n\n{Block}\n\n{Quote}";

        var parts = ComposeBodyParts.Split(body, Quote, Block);

        parts.Own.Should().Be("Thanks!");
        parts.Signature.Should().Be(Block);
        parts.Quote.Should().Be(Quote);
        ComposeBodyParts.Join(parts.Own, parts.Quote, parts.Signature).Should().Be(body);
    }

    /// <summary>
    /// Verifies text that only ends like the signature is not treated as one.
    /// </summary>
    [Fact]
    public void Split_TextEndingInsideALine_IsNotCutAsSignature()
    {
        var parts = ComposeBodyParts.Split("see you-- \nBest,\nMe", string.Empty, Block);

        parts.Signature.Should().BeEmpty();
        parts.Own.Should().Be("see you-- \nBest,\nMe");
    }

    /// <summary>
    /// Verifies the signature block is empty for a missing or blank signature and has the separator line otherwise.
    /// </summary>
    /// <param name="signature">The signature.</param>
    /// <param name="expected">The expected block.</param>
    [Theory]
    [InlineData(null, "")]
    [InlineData("  ", "")]
    [InlineData("Me", "-- \nMe")]
    [InlineData("A\r\nB", "-- \nA\nB")]
    public void Block_Signature_AddsSeparatorLine(string? signature, string expected)
    {
        SignatureText.Block(signature).Should().Be(expected);
    }

    /// <summary>
    /// Verifies writing help sends only the user's own text and keeps the signature when the answer replaces it.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ReplaceCommand_BodyWithSignature_SendsOnlyOwnTextAndKeepsSignature()
    {
        var dispatcher = new FakeDispatcher();
        dispatcher.OnStream<RewriteTextQuery, AiOutput>(
            (_, token) => AiAssistViewModelTests.Parts([new AiOutput(AiOutputKind.Text, "Better")], token));
        var text = $"old\n\n{Block}\n\n{Quote}";
        var assist = new ComposeAssistViewModel(
            dispatcher, TestLocalizer.English(), () => text, value => text = value, Quote, null, getSignature: () => Block);

        assist.RewriteCommand.Execute(AiWritingAction.Polish);
        await assist.Running;
        assist.ReplaceCommand.Execute(null);

        dispatcher.Sent<RewriteTextQuery>().Should().ContainSingle().Which.Text.Should().Be("old");
        text.Should().Be($"Better\n\n{Block}\n\n{Quote}");
    }

    /// <summary>
    /// Creates a window that continues a stored draft.
    /// </summary>
    /// <param name="dispatcher">The dispatcher.</param>
    /// <param name="body">The text of the draft.</param>
    /// <param name="accounts">The accounts; the first one sent the draft.</param>
    /// <returns>The view model.</returns>
    private static ComposeViewModel CreateResumed(FakeDispatcher dispatcher, string body, params MailAccount[] accounts)
    {
        var id = Guid.NewGuid();
        var message = new OutgoingMessage { To = ["bob@example.com"], Subject = "Plans", TextBody = body };
        return new ComposeViewModel(
            dispatcher,
            new FakeDialogService(),
            TestLocalizer.English(),
            accounts,
            new ComposeRequest(
                ComposeMode.New, accounts[0].Id, string.Empty, string.Empty, string.Empty, null, Draft: new LocalDraftContent(id, accounts[0].Id, message)));
    }

    /// <summary>
    /// Verifies a resumed draft that ends with the signature of its account gets that signature swapped, not a second one.
    /// </summary>
    [Fact]
    public void SelectedAccount_ChangedInResumedDraftWithSignature_SwapsInsteadOfDuplicating()
    {
        var first = Account("a@example.com", "First");
        var second = Account("b@example.com", "Second");
        var viewModel = CreateResumed(new FakeDispatcher(), "Hello\n\n-- \nFirst", first, second);

        viewModel.SelectedAccount = second;

        viewModel.Body.Should().Be("Hello\n\n-- \nSecond");
    }

    /// <summary>
    /// Verifies a resumed draft without a signature is not given one when the sender changes.
    /// </summary>
    [Fact]
    public void SelectedAccount_ChangedInResumedDraftWithoutSignature_KeepsBody()
    {
        var first = Account("a@example.com", "First");
        var second = Account("b@example.com", "Second");
        var viewModel = CreateResumed(new FakeDispatcher(), "Hello", first, second);

        viewModel.SelectedAccount = second;

        viewModel.Body.Should().Be("Hello");
    }

    /// <summary>
    /// Verifies a draft that holds nothing but the signature is deleted once every field was cleared.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task AutoSaveDraftAsync_OnlySignatureLeft_DiscardsStoredDraft()
    {
        var dispatcher = new FakeDispatcher();
        var answers = 0;
        dispatcher.On<SaveDraftCommand>(_ => new DraftReference("Drafts", 7, (uint)(++answers)));
        dispatcher.On<DiscardDraftCommand>(_ => Unit.Value);
        var account = Account("me@example.com", "Best,\nMe");
        var viewModel = new ComposeViewModel(dispatcher, new FakeDialogService(), TestLocalizer.English(), [account], NewMessage(account))
        {
            To = "a@x.com",
        };
        await viewModel.AutoSaveDraftAsync();

        viewModel.To = string.Empty;
        await viewModel.AutoSaveDraftAsync();

        dispatcher.Sent<DiscardDraftCommand>().Should().ContainSingle();
    }

    /// <summary>
    /// Verifies a window holding only the signature and a blank subject saves no draft.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task AutoSaveDraftAsync_OnlySignatureAndBlankSubject_SavesNothing()
    {
        var dispatcher = new FakeDispatcher();
        dispatcher.On<SaveDraftCommand>(_ => new DraftReference("Drafts", 7, 1));
        var account = Account("me@example.com", "Best,\nMe");
        var viewModel = new ComposeViewModel(dispatcher, new FakeDialogService(), TestLocalizer.English(), [account], NewMessage(account))
        {
            Subject = "  ",
        };

        await viewModel.AutoSaveDraftAsync();

        dispatcher.Sent<SaveDraftCommand>().Should().BeEmpty();
    }

    /// <summary>
    /// Verifies the signature of the new sender is put in when the message comes back from the HTML editor.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task FormatAsHtml_SenderChangedWhileInEditor_SwapsSignatureOnReturn()
    {
        var first = Account("a@example.com", "First");
        var second = Account("b@example.com", "Second");
        var viewModel = Create(NewMessage(first), first, second);
        viewModel.FormatAsHtml = true;
        viewModel.SelectedAccount = second;
        viewModel.ReadEditorAsync = () => Task.FromResult<HtmlEditorContent?>(
            new HtmlEditorContent("Hi<br>--<br>First", "Hi\n\n--\nFirst"));

        viewModel.FormatAsHtml = false;
        await Task.Yield();

        viewModel.Body.Should().Be("Hi\n\n-- \nSecond");
    }

    /// <summary>
    /// Verifies the split finds a signature whose trailing space was dropped, and text typed below it stays the user's.
    /// </summary>
    [Fact]
    public void Split_SignatureWithoutTrailingSpaceAndTextBelow_SeparatesSignature()
    {
        var parts = ComposeBodyParts.Split("Hi\n\n--\nBest,\nMe  \nP.S. call me\n", string.Empty, Block);

        parts.Signature.Should().Be(Block);
        parts.Own.Should().Be("Hi\n\nP.S. call me");
    }

    /// <summary>
    /// Verifies the split finds a signature followed only by blank lines and spaces.
    /// </summary>
    [Fact]
    public void Split_SignatureFollowedByBlankLines_SeparatesSignature()
    {
        var parts = ComposeBodyParts.Split($"Hi\n\n{Block}\n \n\n", string.Empty, Block);

        parts.Signature.Should().Be(Block);
        parts.Own.Should().Be("Hi");
    }
}
