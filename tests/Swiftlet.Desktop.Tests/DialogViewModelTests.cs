using AwesomeAssertions;
using Mediator;
using Swiftlet.Application.Accounts;
using Swiftlet.Application.Queries;
using Swiftlet.Application.Sending;
using Swiftlet.Desktop.Services;
using Swiftlet.Desktop.ViewModels;
using Swiftlet.Desktop.ViewModels.Compose;
using Swiftlet.Domain.Accounts;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests for <see cref="AddAccountViewModel"/> and <see cref="ComposeViewModel"/>.
/// </summary>
public class DialogViewModelTests
{
    /// <summary>
    /// Verifies a known provider fills the server settings and hints at app passwords.
    /// </summary>
    [Fact]
    public void Email_KnownProvider_FillsServerSettings()
    {
        var viewModel = new AddAccountViewModel(new FakeDispatcher(), TestLocalizer.Chinese());

        viewModel.Email = "me@gmail.com";

        viewModel.ImapHost.Should().Be("imap.gmail.com");
        viewModel.SmtpHost.Should().Be("smtp.gmail.com");
        viewModel.SmtpPort.Should().Be("465");
        viewModel.ProviderHint.Should().Contain("应用专用密码");
        viewModel.ShowAdvanced.Should().BeFalse();
    }

    /// <summary>
    /// Verifies a Microsoft address is pointed at the Microsoft sign-in instead of an app password.
    /// </summary>
    [Fact]
    public void Email_MicrosoftAddress_HintsAtMicrosoftSignIn()
    {
        var viewModel = new AddAccountViewModel(new FakeDispatcher(), TestLocalizer.Chinese());

        viewModel.Email = "me@hotmail.com";

        viewModel.ProviderHint.Should().Contain("使用 Microsoft 登录").And.NotContain("应用专用密码");
    }

    /// <summary>
    /// Verifies the servers of a provider passed while typing a longer domain are taken back.
    /// </summary>
    [Fact]
    public void Email_TypedPastKnownDomain_ClearsFilledServers()
    {
        var viewModel = new AddAccountViewModel(new FakeDispatcher(), TestLocalizer.Chinese());
        viewModel.Email = "me@mail.com";

        viewModel.Email = "me@mail.company.com";

        viewModel.ImapHost.Should().BeEmpty();
        viewModel.SmtpHost.Should().BeEmpty();
        viewModel.SmtpPort.Should().Be("465");
        viewModel.SmtpUseSsl.Should().BeTrue();
        viewModel.ShowAdvanced.Should().BeTrue();
    }

    /// <summary>
    /// Verifies a server changed by hand survives a later change of the address.
    /// </summary>
    [Fact]
    public void Email_ChangedAfterEditingServer_KeepsEditedServer()
    {
        var viewModel = new AddAccountViewModel(new FakeDispatcher(), TestLocalizer.Chinese());
        viewModel.Email = "me@mail.com";
        viewModel.ImapHost = "imap.corp.example";

        viewModel.Email = "me@corp.example";

        viewModel.ImapHost.Should().Be("imap.corp.example");
        viewModel.SmtpHost.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies a password cannot be submitted to the Microsoft servers, but can to a server typed by hand.
    /// </summary>
    [Fact]
    public void AddCommand_MicrosoftAddress_DisabledUntilServerChanged()
    {
        var viewModel = new AddAccountViewModel(new FakeDispatcher(), TestLocalizer.Chinese());
        viewModel.Email = "me@outlook.com";
        viewModel.Password = "secret";
        viewModel.AddCommand.CanExecute(null).Should().BeFalse();

        viewModel.ImapHost = "imap.relay.example";

        viewModel.AddCommand.CanExecute(null).Should().BeTrue();
    }

    /// <summary>
    /// Verifies the hint of a Microsoft address is still shown after a sign-in attempt ends.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SignInWithMicrosoft_Finished_KeepsProviderHint()
    {
        var viewModel = new AddAccountViewModel(new FakeDispatcher(), TestLocalizer.Chinese());
        viewModel.Email = "me@hotmail.com";
        var hint = viewModel.ProviderHint;

        await viewModel.SignInWithMicrosoftCommand.ExecuteAsync(null);

        viewModel.ProviderHint.Should().Be(hint);
    }

    /// <summary>
    /// Verifies an unknown provider reveals the server settings, and a later known one hides them again.
    /// </summary>
    [Fact]
    public void Email_UnknownThenKnownProvider_TogglesAdvancedSection()
    {
        var viewModel = new AddAccountViewModel(new FakeDispatcher(), TestLocalizer.Chinese());

        viewModel.Email = "me@corp.example";
        viewModel.ShowAdvanced.Should().BeTrue();
        viewModel.ProviderHint.Should().Contain("未识别");

        viewModel.Email = "me@qq.com";
        viewModel.ShowAdvanced.Should().BeFalse();
    }

    /// <summary>
    /// Verifies a provider with a known app password page gets a link to it.
    /// </summary>
    /// <param name="email">The entered address.</param>
    /// <param name="page">The expected page.</param>
    /// <param name="text">A part of the expected link text.</param>
    [Theory]
    [InlineData("me@gmail.com", "https://myaccount.google.com/apppasswords", "Gmail")]
    [InlineData("me@googlemail.com", "https://myaccount.google.com/apppasswords", "Gmail")]
    [InlineData("me@icloud.com", "https://account.apple.com/", "iCloud")]
    [InlineData("me@me.com", "https://account.apple.com/", "iCloud")]
    public void AppPasswordLink_KnownProvider_PointsAtItsPage(string email, string page, string text)
    {
        var viewModel = new AddAccountViewModel(new FakeDispatcher(), TestLocalizer.Chinese());
        var changes = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        viewModel.Email = email;

        viewModel.ShowAppPasswordLink.Should().BeTrue();
        viewModel.AppPasswordPage.Should().Be(new Uri(page));
        viewModel.AppPasswordLinkText.Should().Contain(text);
        changes.Should()
            .Contain(nameof(AddAccountViewModel.ShowAppPasswordLink))
            .And.Contain(nameof(AddAccountViewModel.AppPasswordPage))
            .And.Contain(nameof(AddAccountViewModel.AppPasswordLinkText));
    }

    /// <summary>
    /// Verifies there is no link for other servers and that a server typed by hand brings it back.
    /// </summary>
    [Fact]
    public void AppPasswordLink_FollowsTypedImapHost()
    {
        var viewModel = new AddAccountViewModel(new FakeDispatcher(), TestLocalizer.Chinese());
        viewModel.ShowAppPasswordLink.Should().BeFalse();

        viewModel.Email = "me@qq.com";
        viewModel.ShowAppPasswordLink.Should().BeFalse();
        viewModel.AppPasswordPage.Should().BeNull();
        viewModel.AppPasswordLinkText.Should().BeEmpty();

        // A custom domain hosted by Google has no preset, so the user types the server by hand.
        viewModel.ImapHost = " IMAP.Gmail.com ";
        viewModel.ShowAppPasswordLink.Should().BeTrue();
    }

    /// <summary>
    /// Verifies the add command needs an email, a password and server hosts.
    /// </summary>
    [Fact]
    public void AddCommand_CanExecute_RequiresEmailPasswordAndServers()
    {
        var viewModel = new AddAccountViewModel(new FakeDispatcher(), TestLocalizer.Chinese());
        viewModel.AddCommand.CanExecute(null).Should().BeFalse();

        viewModel.Email = "me@gmail.com";
        viewModel.AddCommand.CanExecute(null).Should().BeFalse();

        viewModel.Password = "secret";
        viewModel.AddCommand.CanExecute(null).Should().BeTrue();

        viewModel.Email = "me@corp.example";
        viewModel.ImapHost = string.Empty;
        viewModel.AddCommand.CanExecute(null).Should().BeFalse();
    }

    /// <summary>
    /// Verifies a successful add sends the command with the entered settings and closes the dialog.
    /// </summary>
    [Fact]
    public async Task AddCommand_Succeeds_SendsCommandAndCloses()
    {
        var dispatcher = new FakeDispatcher();
        dispatcher.On<AddAccountCommand>(_ => Guid.NewGuid());
        var viewModel = new AddAccountViewModel(dispatcher, TestLocalizer.Chinese()) { Email = "me@gmail.com", Password = "secret" };
        bool? closed = null;
        viewModel.CloseRequested += (_, added) => closed = added;

        await viewModel.AddCommand.ExecuteAsync(null);

        closed.Should().BeTrue();
        var command = dispatcher.Sent<AddAccountCommand>().Should().ContainSingle().Subject;
        command.DisplayName.Should().BeEmpty("the handler fills in a name and knows that none was typed");
        command.Imap!.Host.Should().Be("imap.gmail.com");
        command.Smtp!.Port.Should().Be(465);
        command.Password.Should().Be("secret");
        viewModel.IsBusy.Should().BeFalse();
    }

    /// <summary>
    /// Verifies the dialog preselects a color no account shows and sends it with a password account.
    /// </summary>
    [Fact]
    public async Task LoadAsync_ExistingAccounts_PreselectsAnUnusedColorAndSendsIt()
    {
        var dispatcher = new FakeDispatcher();
        var accounts = AccountColors.Palette.Skip(1).Select((color, i) =>
        {
            var account = TestData.Account($"me{i}@example.com");
            account.ChangeColor(color);
            return account;
        }).ToList();
        dispatcher.On<GetAccountsQuery>(_ => accounts);
        dispatcher.On<AddAccountCommand>(_ => Guid.NewGuid());
        var viewModel = new AddAccountViewModel(dispatcher, TestLocalizer.Chinese()) { Email = "me@gmail.com", Password = "secret" };

        await viewModel.LoadAsync();
        await viewModel.AddCommand.ExecuteAsync(null);

        viewModel.Color.Should().Be(AccountColors.Palette[0]);
        dispatcher.Sent<AddAccountCommand>().Single().Color.Should().Be(AccountColors.Palette[0]);
    }

    /// <summary>
    /// Verifies a color chosen in the dialog is sent with a browser sign-in.
    /// </summary>
    [Fact]
    public async Task SignInWithMicrosoft_ColorChosen_SendsIt()
    {
        var dispatcher = new FakeDispatcher();
        dispatcher.On<AddOAuthAccountCommand>(_ => Guid.NewGuid());
        var viewModel = new AddAccountViewModel(dispatcher, TestLocalizer.Chinese()) { Color = "#6B6F00" };

        await viewModel.SignInWithMicrosoftCommand.ExecuteAsync(null);

        dispatcher.Sent<AddOAuthAccountCommand>().Single().Color.Should().Be("#6B6F00");
    }

    /// <summary>
    /// Verifies the dialog still opens when the accounts cannot be read; the handler then picks the color.
    /// </summary>
    [Fact]
    public async Task LoadAsync_QueryFails_LeavesTheColorOpen()
    {
        var dispatcher = new FakeDispatcher();
        dispatcher.On<GetAccountsQuery>(_ => throw new InvalidOperationException("database busy"));
        var viewModel = new AddAccountViewModel(dispatcher, TestLocalizer.Chinese());

        await viewModel.LoadAsync();

        viewModel.Color.Should().BeNull();
    }

    /// <summary>
    /// Verifies a failed login keeps the dialog open and shows the error.
    /// </summary>
    [Fact]
    public async Task AddCommand_LoginFails_ShowsErrorAndStaysOpen()
    {
        var dispatcher = new FakeDispatcher();
        dispatcher.On<AddAccountCommand>(_ => throw new InvalidOperationException("Authentication failed"));
        var viewModel = new AddAccountViewModel(dispatcher, TestLocalizer.Chinese()) { Email = "me@gmail.com", Password = "wrong" };
        var closed = false;
        viewModel.CloseRequested += (_, _) => closed = true;

        await viewModel.AddCommand.ExecuteAsync(null);

        closed.Should().BeFalse();
        viewModel.ErrorMessage.Should().Be("Authentication failed");
        viewModel.IsBusy.Should().BeFalse();
    }

    /// <summary>
    /// Verifies non-numeric ports are rejected before contacting the server.
    /// </summary>
    [Fact]
    public async Task AddCommand_InvalidPort_ShowsErrorWithoutDispatching()
    {
        var dispatcher = new FakeDispatcher();
        var viewModel = new AddAccountViewModel(dispatcher, TestLocalizer.Chinese()) { Email = "me@gmail.com", Password = "secret", ImapPort = "abc" };

        await viewModel.AddCommand.ExecuteAsync(null);

        viewModel.ErrorMessage.Should().Contain("端口");
        viewModel.ShowAdvanced.Should().BeTrue();
        dispatcher.Requests.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies cancelling closes the dialog with a negative result.
    /// </summary>
    [Fact]
    public void CancelCommand_Executed_ClosesWithFalse()
    {
        var viewModel = new AddAccountViewModel(new FakeDispatcher(), TestLocalizer.Chinese());
        bool? closed = null;
        viewModel.CloseRequested += (_, added) => closed = added;

        viewModel.CancelCommand.Execute(null);

        closed.Should().BeFalse();
    }

    /// <summary>
    /// Creates a compose view model for a new message.
    /// </summary>
    /// <param name="dispatcher">The dispatcher.</param>
    /// <param name="dialogs">The dialogs.</param>
    /// <returns>The view model.</returns>
    private static ComposeViewModel CreateCompose(FakeDispatcher dispatcher, FakeDialogService? dialogs = null)
    {
        var account = TestData.Account();
        return new ComposeViewModel(
            dispatcher,
            dialogs ?? new FakeDialogService(),
            TestLocalizer.Chinese(),
            [account],
            new ComposeRequest(ComposeMode.New, account.Id, string.Empty, string.Empty, string.Empty, null));
    }

    /// <summary>
    /// Verifies the request pre-fills the compose window.
    /// </summary>
    [Fact]
    public void Constructor_ReplyRequest_PrefillsFields()
    {
        var account = TestData.Account();
        var request = new ComposeRequest(ComposeMode.Reply, account.Id, "bob@x.com", "Re: Hi", "quoted", "<1@x.com>");

        var viewModel = new ComposeViewModel(new FakeDispatcher(), new FakeDialogService(), TestLocalizer.Chinese(), [account], request);

        viewModel.Title.Should().Be("回复");
        viewModel.SelectedAccount.Should().BeSameAs(account);
        viewModel.To.Should().Be("bob@x.com");
        viewModel.Subject.Should().Be("Re: Hi");
        viewModel.Body.Should().Be("quoted");
    }

    /// <summary>
    /// Verifies a new window starts without the Cc and Bcc fields and keeps them once they are asked for.
    /// </summary>
    [Fact]
    public void ShowCcBccCommand_NewMessage_ShowsTheFieldsAndKeepsThem()
    {
        var viewModel = CreateCompose(new FakeDispatcher());
        viewModel.IsCcBccShown.Should().BeFalse();

        viewModel.ShowCcBccCommand.Execute(null);
        viewModel.ShowCcBccCommand.Execute(null);

        viewModel.IsCcBccShown.Should().BeTrue();
    }

    /// <summary>
    /// Verifies sending without recipients fails fast.
    /// </summary>
    [Fact]
    public async Task SendCommand_NoRecipients_ShowsErrorWithoutDispatching()
    {
        var dispatcher = new FakeDispatcher();
        var viewModel = CreateCompose(dispatcher);

        await viewModel.SendCommand.ExecuteAsync(null);

        viewModel.ErrorMessage.Should().Contain("收件人");
        dispatcher.Requests.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies addresses without an at-sign are rejected.
    /// </summary>
    [Fact]
    public async Task SendCommand_InvalidAddress_ShowsError()
    {
        var dispatcher = new FakeDispatcher();
        var viewModel = CreateCompose(dispatcher);
        viewModel.To = "a@x.com; nope";

        await viewModel.SendCommand.ExecuteAsync(null);

        viewModel.ErrorMessage.Should().Contain("nope");
        dispatcher.Requests.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies a successful send builds the outgoing message, reads attachments and closes the window.
    /// </summary>
    [Fact]
    public async Task SendCommand_Valid_SendsMessageWithAttachmentAndCloses()
    {
        var path = Path.Combine(Path.GetTempPath(), $"swiftlet-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(path, "attached", TestContext.Current.CancellationToken);
        var dispatcher = new FakeDispatcher();
        dispatcher.On<SendMessageCommand>(_ => Unit.Value);
        var dialogs = new FakeDialogService();
        dialogs.PickedFiles.Add(path);
        var viewModel = CreateCompose(dispatcher, dialogs);
        viewModel.To = "a@x.com, b@x.com";
        viewModel.Cc = "c@x.com";
        viewModel.Bcc = "d@x.com";
        viewModel.Subject = "Plan";
        viewModel.Body = "Hello";
        bool? closed = null;
        viewModel.CloseRequested += (_, sent) => closed = sent;

        try
        {
            await viewModel.AddAttachmentsCommand.ExecuteAsync(null);
            await viewModel.AddAttachmentsCommand.ExecuteAsync(null);
            viewModel.Attachments.Should().ContainSingle();

            await viewModel.SendCommand.ExecuteAsync(null);

            closed.Should().BeTrue();
            var command = dispatcher.Sent<SendMessageCommand>().Should().ContainSingle().Subject;
            command.AccountId.Should().Be(viewModel.SelectedAccount!.Id);
            command.Message.To.Should().Equal("a@x.com", "b@x.com");
            command.Message.Cc.Should().Equal("c@x.com");
            command.Message.Bcc.Should().Equal("d@x.com");
            command.Message.Subject.Should().Be("Plan");
            command.Message.TextBody.Should().Be("Hello");
            command.Message.Attachments.Should().ContainSingle().Which.FileName.Should().Be(Path.GetFileName(path));
            command.Message.Attachments[0].Content.ToArray().Should().Equal("attached"u8.ToArray());
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Verifies a failed send keeps the window open with the draft intact.
    /// </summary>
    [Fact]
    public async Task SendCommand_ServerRejects_ShowsErrorAndStaysOpen()
    {
        var dispatcher = new FakeDispatcher();
        dispatcher.On<SendMessageCommand>(_ => throw new IOException("550 rejected"));
        var viewModel = CreateCompose(dispatcher);
        viewModel.To = "a@x.com";
        viewModel.Body = "draft";
        var closed = false;
        viewModel.CloseRequested += (_, _) => closed = true;

        await viewModel.SendCommand.ExecuteAsync(null);

        closed.Should().BeFalse();
        viewModel.ErrorMessage.Should().StartWith("发送失败").And.Contain("550 rejected");
        viewModel.Body.Should().Be("draft");
        viewModel.IsSending.Should().BeFalse();
    }

    /// <summary>
    /// Verifies an attachment can be removed from the list.
    /// </summary>
    [Fact]
    public async Task RemoveCommand_Attachment_RemovesItFromList()
    {
        var path = Path.Combine(Path.GetTempPath(), $"swiftlet-remove-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(path, "x", TestContext.Current.CancellationToken);
        try
        {
            var dialogs = new FakeDialogService();
            dialogs.PickedFiles.Add(path);
            var viewModel = CreateCompose(new FakeDispatcher(), dialogs);
            await viewModel.AddAttachmentsCommand.ExecuteAsync(null);

            viewModel.Attachments[0].RemoveCommand.Execute(null);

            viewModel.Attachments.Should().BeEmpty();
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Verifies cancelling closes the window with a negative result.
    /// </summary>
    [Fact]
    public void CancelCommand_Compose_ClosesWithFalse()
    {
        var viewModel = CreateCompose(new FakeDispatcher());
        bool? closed = null;
        viewModel.CloseRequested += (_, sent) => closed = sent;

        viewModel.CancelCommand.Execute(null);

        closed.Should().BeFalse();
    }
}
