using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Swiftlet.Application.Abstractions;
using Swiftlet.Application.Ai;
using Swiftlet.Application.Contacts;
using Swiftlet.Application.Sending;
using Swiftlet.Desktop.Formatting;
using Swiftlet.Desktop.Localization;
using Swiftlet.Desktop.Services;
using Swiftlet.Desktop.ViewModels.Ai;
using Swiftlet.Domain.Contacts;
using Swiftlet.Domain.Accounts;

namespace Swiftlet.Desktop.ViewModels.Compose;

/// <summary>
/// A file chosen to be attached to a message being composed.
/// </summary>
public sealed class ComposeAttachmentViewModel
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ComposeAttachmentViewModel"/> class.
    /// </summary>
    /// <param name="path">The full path of the file.</param>
    /// <param name="remove">The action invoked to remove the attachment from the message.</param>
    public ComposeAttachmentViewModel(string path, Action<ComposeAttachmentViewModel> remove)
    {
        Path = path;
        RemoveCommand = new RelayCommand(() => remove(this));
    }

    /// <summary>
    /// Gets the full path of the file.
    /// </summary>
    public string Path { get; }

    /// <summary>
    /// Gets the command that removes the attachment from the message.
    /// </summary>
    public IRelayCommand RemoveCommand { get; }

    /// <summary>
    /// Gets the file name.
    /// </summary>
    public string FileName => System.IO.Path.GetFileName(Path);

    /// <summary>
    /// Gets the text shown in the attachment list.
    /// </summary>
    public string Label
    {
        get
        {
            var info = new FileInfo(Path);
            return info.Exists ? $"{FileName} ({FileSizeFormatter.Format(info.Length)})" : FileName;
        }
    }
}

/// <summary>
/// The view model of a compose window.
/// </summary>
public sealed partial class ComposeViewModel : ObservableObject
{
    /// <summary>
    /// The request dispatcher.
    /// </summary>
    private readonly IRequestDispatcher _dispatcher;

    /// <summary>
    /// The dialog service.
    /// </summary>
    private readonly IDialogService _dialogs;

    /// <summary>
    /// The localizer.
    /// </summary>
    private readonly ILocalizer _localizer;

    /// <summary>
    /// The Message-ID being replied to, if any.
    /// </summary>
    private readonly string? _inReplyTo;

    /// <summary>
    /// The logger, if any.
    /// </summary>
    private readonly ILogger? _logger;

    /// <summary>
    /// The order of contact names in the suggestions.
    /// </summary>
    private readonly NameOrder _nameOrder;

    /// <summary>
    /// The HTML the rich text editor held when the message was last switched to plain text, so that switching back restores it.
    /// </summary>
    private string? _savedHtml;

    /// <summary>
    /// The plain text that belongs to <see cref="_savedHtml"/>; the HTML is restored only while the plain text is unchanged.
    /// </summary>
    private string? _savedText;

    /// <summary>
    /// The number of the last request made to the rich text editor.
    /// </summary>
    private int _editorVersion;

    /// <summary>
    /// The task that reads the text of the rich text editor after a switch to plain text, if one is running.
    /// </summary>
    private Task? _takeTextTask;

    /// <summary>
    /// Initializes a new instance of the <see cref="ComposeViewModel"/> class.
    /// </summary>
    /// <param name="dispatcher">The request dispatcher.</param>
    /// <param name="dialogs">The dialog service.</param>
    /// <param name="localizer">The localizer.</param>
    /// <param name="accounts">The accounts that can send.</param>
    /// <param name="request">The initial values.</param>
    /// <param name="logger">The logger; optional.</param>
    /// <param name="nameOrder">The order of contact names in the suggestions.</param>
    /// <param name="ai">The AI settings; without them, or while AI is not set up, there is no writing help.</param>
    public ComposeViewModel(
        IRequestDispatcher dispatcher,
        IDialogService dialogs,
        ILocalizer localizer,
        IReadOnlyList<MailAccount> accounts,
        ComposeRequest request,
        ILogger<ComposeViewModel>? logger = null,
        NameOrder nameOrder = NameOrder.Auto,
        IAiSettings? ai = null)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(request);
        _dispatcher = dispatcher;
        _dialogs = dialogs;
        _localizer = localizer;
        _inReplyTo = request.InReplyTo;
        _logger = logger;
        _nameOrder = nameOrder;
        Suggestions = [];
        Accounts = accounts;
        Title = request.Mode switch
        {
            ComposeMode.Reply => localizer["Compose_TitleReply"],
            ComposeMode.Forward => localizer["Compose_TitleForward"],
            _ => localizer["Compose_TitleNew"],
        };
        SelectedAccount = accounts.FirstOrDefault(a => a.Id == request.AccountId) ?? (accounts.Count > 0 ? accounts[0] : null);
        To = request.To;
        Cc = string.Empty;
        Bcc = string.Empty;
        Subject = request.Subject;
        Body = request.Body;
        ErrorMessage = string.Empty;
        if (ai?.Ai.IsReady == true)
        {
            var source = request is { Mode: ComposeMode.Reply, AccountId: { } account, SourceMessageId: { } message }
                ? ((Guid, Guid)?)(account, message)
                : null;
            Assist = new ComposeAssistViewModel(
                dispatcher, localizer, () => Body, text => Body = text, request.Quote, source, logger);
        }
    }

    /// <summary>
    /// Gets the writing help, or <see langword="null"/> when AI is not set up.
    /// </summary>
    public ComposeAssistViewModel? Assist { get; }

    /// <summary>
    /// Raised when the window should close; the argument is <see langword="true"/> if the message was sent.
    /// </summary>
    public event EventHandler<bool>? CloseRequested;

    /// <summary>
    /// Gets the window title.
    /// </summary>
    public string Title { get; }

    /// <summary>
    /// Gets the accounts that can send.
    /// </summary>
    public IReadOnlyList<MailAccount> Accounts { get; }

    /// <summary>
    /// Gets the attachments added so far.
    /// </summary>
    public ObservableCollection<ComposeAttachmentViewModel> Attachments { get; } = [];

    /// <summary>
    /// Gets or sets the addresses suggested while recipients are typed.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<RecipientSuggestion> Suggestions { get; set; }

    /// <summary>
    /// Gets or sets the sending account.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial MailAccount? SelectedAccount { get; set; }

    /// <summary>
    /// Gets or sets the To recipients, separated by commas or semicolons.
    /// </summary>
    [ObservableProperty]
    public partial string To { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the Cc and Bcc fields are shown. They are rarely needed, so a window starts
    /// without them; once shown they stay, so that nobody is sent a message through a field that is out of sight.
    /// </summary>
    [ObservableProperty]
    public partial bool IsCcBccShown { get; set; }

    /// <summary>
    /// Gets or sets the Cc recipients.
    /// </summary>
    [ObservableProperty]
    public partial string Cc { get; set; }

    /// <summary>
    /// Gets or sets the Bcc recipients.
    /// </summary>
    [ObservableProperty]
    public partial string Bcc { get; set; }

    /// <summary>
    /// Gets or sets the subject.
    /// </summary>
    [ObservableProperty]
    public partial string Subject { get; set; }

    /// <summary>
    /// Gets or sets the plain-text body.
    /// </summary>
    [ObservableProperty]
    public partial string Body { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the message is written and sent as formatted HTML (with its plain text as
    /// the alternative). Off, which is the default, the message is plain text only.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFormat))]
    [NotifyPropertyChangedFor(nameof(CanUseAssist))]
    public partial bool FormatAsHtml { get; set; }

    /// <summary>
    /// Gets the request the rich text editor starts from: the plain text typed so far, converted each time the HTML mode is
    /// chosen (or the formatted text saved before).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditorHtml))]
    public partial HtmlEditorRequest? EditorRequest { get; private set; }

    /// <summary>
    /// Gets the HTML the rich text editor starts with.
    /// </summary>
    public string? EditorHtml => EditorRequest?.Html;

    /// <summary>
    /// Gets a value indicating whether the text of the rich text editor is still being read after a switch to plain text.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUseAssist))]
    public partial bool IsTakingText { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the writing help can work on the plain text, which it can while the message is
    /// plain text and the text of the editor has been taken over.
    /// </summary>
    public bool CanUseAssist => !FormatAsHtml && !IsTakingText;

    /// <summary>
    /// Gets or sets the function that reads the content of the rich text editor, set by the window while it shows one.
    /// </summary>
    public Func<Task<HtmlEditorContent?>>? ReadEditorAsync { get; set; }

    /// <summary>
    /// Gets a value indicating whether the formatting buttons work, which they do only while the message is written as HTML.
    /// </summary>
    public bool CanFormat => FormatAsHtml;

    /// <summary>
    /// Gets or sets the last error to show to the user.
    /// </summary>
    [ObservableProperty]
    public partial string ErrorMessage { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the message is being sent.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial bool IsSending { get; set; }

    /// <summary>
    /// Loads the recipient suggestions from the address book.
    /// </summary>
    /// <returns>A task that completes when the suggestions are available or loading failed.</returns>
    public async Task InitializeAsync()
    {
        try
        {
            var book = await _dispatcher.SendAsync(new GetAddressBookQuery());
            Suggestions = RecipientSuggestions.From(book, _nameOrder);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Suggestions are a convenience: the message can be written and sent without them.
            _logger?.LogWarning(ex, "The recipient suggestions could not be loaded");
        }
    }

    /// <summary>
    /// Sends the message and closes the window on success.
    /// </summary>
    /// <returns>A task that completes when the message was sent or the attempt failed.</returns>
    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        ErrorMessage = string.Empty;
        var to = RecipientList.Split(To);
        var cc = RecipientList.Split(Cc);
        var bcc = RecipientList.Split(Bcc);
        var all = to.Concat(cc).Concat(bcc).ToList();
        if (all.Count == 0)
        {
            ErrorMessage = _localizer["Compose_NoRecipients"];
            return;
        }

        var invalid = all.FirstOrDefault(a => !RecipientList.Parse(a).Address.Contains('@', StringComparison.Ordinal));
        if (invalid is not null)
        {
            ErrorMessage = _localizer.Format("Compose_InvalidRecipient", invalid);
            return;
        }

        IsSending = true;
        try
        {
            if (_takeTextTask is not null)
            {
                // The switch to plain text is still reading the editor; the text it takes over is what is sent.
                await _takeTextTask;
            }

            var attachments = new List<OutgoingAttachment>();
            foreach (var attachment in Attachments)
            {
                var content = await File.ReadAllBytesAsync(attachment.Path);
                attachments.Add(new OutgoingAttachment(attachment.FileName, "application/octet-stream", content));
            }

            var html = FormatAsHtml ? await ReadHtmlContentAsync() : null;
            var message = new OutgoingMessage
            {
                To = to,
                Cc = cc,
                Bcc = bcc,
                Subject = Subject,
                TextBody = html?.Text ?? Body,
                HtmlBody = html is null ? null : ToDocument(html.Html),
                Attachments = attachments,
                InReplyTo = _inReplyTo,
            };
            await _dispatcher.SendAsync(new SendMessageCommand(SelectedAccount!.Id, message));
            CloseRequested?.Invoke(this, true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Keep the window open with the draft intact so the user can retry or fix the problem.
            ErrorMessage = _localizer.Format("Compose_SendFailed", ex.Message);
        }
        finally
        {
            IsSending = false;
        }
    }

    /// <summary>
    /// Reads what the rich text editor holds. Without a loaded page the content is still the one that was requested, so
    /// that is used.
    /// </summary>
    /// <returns>The content of the editor.</returns>
    /// <exception cref="InvalidOperationException">The editor could not be read; sending it anyway could send old text.</exception>
    private async Task<HtmlEditorContent> ReadHtmlContentAsync()
    {
        HtmlEditorContent? content;
        try
        {
            content = ReadEditorAsync is null ? null : await ReadEditorAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "The rich text editor could not be read for sending");
            throw new InvalidOperationException(_localizer["Compose_EditorUnreadable"], ex);
        }

        return content ?? new HtmlEditorContent(EditorHtml ?? PlainTextHtml.FromPlainText(Body), Body);
    }

    /// <summary>
    /// Wraps an HTML fragment into the complete document that is sent.
    /// </summary>
    /// <param name="fragment">The HTML of the body.</param>
    /// <returns>A complete HTML document.</returns>
    private static string ToDocument(string fragment)
    {
        // The wrapper keeps runs of spaces and line breaks the way they were typed; it carries no colors.
        return $"<!DOCTYPE html><html><head><meta charset=\"utf-8\"></head><body><div style=\"white-space:pre-wrap\">{fragment}</div></body></html>";
    }

    /// <summary>
    /// Moves the text between the two editors when the mode changes. Choosing HTML restores the formatted text the editor
    /// held before, as long as the plain text was not changed in between; otherwise the editor starts from the plain text.
    /// Going back to plain text keeps the text of the editor and remembers its formatting.
    /// </summary>
    /// <param name="value">Whether the message is written as HTML.</param>
    partial void OnFormatAsHtmlChanged(bool value)
    {
        if (!value)
        {
            IsTakingText = true;
            _takeTextTask = TakeTextFromEditorAsync();
        }
        else if (!IsTakingText)
        {
            // While the text is still being read the editor was never left, so it keeps what it has.
            var html = _savedHtml is not null && string.Equals(_savedText, Body, StringComparison.Ordinal)
                ? _savedHtml
                : PlainTextHtml.FromPlainText(Body);
            EditorRequest = new HtmlEditorRequest(html, ++_editorVersion);
        }
    }

    /// <summary>
    /// Copies the text of the rich text editor into the plain text body, and remembers its formatting. When the editor
    /// cannot be read the message stays in HTML mode with its text untouched, and the user is told.
    /// </summary>
    /// <returns>A task that completes when the text was taken over, or the switch was undone.</returns>
    private async Task TakeTextFromEditorAsync()
    {
        try
        {
            var content = ReadEditorAsync is null ? null : await ReadEditorAsync();
            if (content is not null && !FormatAsHtml)
            {
                _savedHtml = content.Html;
                _savedText = content.Text;
                Body = content.Text;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Taking the plain text of an editor that cannot be read would lose what was typed, so stay in HTML mode.
            _logger?.LogWarning(ex, "The text of the rich text editor could not be read");
            ErrorMessage = _localizer["Compose_EditorUnreadable"];
            FormatAsHtml = true;
        }
        finally
        {
            IsTakingText = false;
            _takeTextTask = null;
        }
    }

    /// <summary>
    /// Shows the Cc and Bcc fields.
    /// </summary>
    [RelayCommand]
    private void ShowCcBcc()
    {
        IsCcBccShown = true;
    }

    /// <summary>
    /// Lets the user pick files and adds them as attachments.
    /// </summary>
    /// <returns>A task that completes when the files have been added.</returns>
    [RelayCommand]
    private async Task AddAttachmentsAsync()
    {
        foreach (var path in await _dialogs.PickFilesAsync())
        {
            if (Attachments.All(a => a.Path != path))
            {
                Attachments.Add(new ComposeAttachmentViewModel(path, a => Attachments.Remove(a)));
            }
        }
    }

    /// <summary>
    /// Closes the window without sending.
    /// </summary>
    [RelayCommand]
    private void Cancel()
    {
        CloseRequested?.Invoke(this, false);
    }

    /// <summary>
    /// Gets a value indicating whether the message can be sent now.
    /// </summary>
    private bool CanSend => !IsSending && SelectedAccount is not null;
}
