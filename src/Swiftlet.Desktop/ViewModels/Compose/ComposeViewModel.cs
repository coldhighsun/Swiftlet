using System.Collections.ObjectModel;
using System.Globalization;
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
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "The SemaphoreSlim never hands out its wait handle, so it holds no unmanaged resource.")]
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
    private string? _inReplyTo;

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
    /// The clock used for the time shown after a draft was saved.
    /// </summary>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Lets one draft save run at a time.
    /// </summary>
    private readonly SemaphoreSlim _draftGate = new(1, 1);

    /// <summary>
    /// The content the window opened with; a draft is saved only once the content differs from it.
    /// </summary>
    private string _baselineSnapshot = string.Empty;

    /// <summary>
    /// The content of the last draft that was saved.
    /// </summary>
    private string? _savedSnapshot;

    /// <summary>
    /// The draft saved last, which the next save replaces.
    /// </summary>
    private DraftReference? _draft;

    /// <summary>
    /// The account the stored draft belongs to, which can differ from the selected one when the user switched the sender
    /// after a save.
    /// </summary>
    private Guid _draftAccountId;

    /// <summary>
    /// Whether the account's server has no Drafts folder, so saving drafts is switched off.
    /// </summary>
    private bool _draftsUnavailable;

    /// <summary>
    /// Whether the message was sent or discarded, so closing the window saves nothing.
    /// </summary>
    private bool _draftFinished;

    /// <summary>
    /// The quote the window was opened with; empty for a new message.
    /// </summary>
    private readonly string _quote;

    /// <summary>
    /// The signature block the window put into the body, or an empty string; it follows the sending account.
    /// </summary>
    private string _signatureBlock = string.Empty;

    /// <summary>
    /// Whether a change of the sending account swaps the signature; off while the window is being built.
    /// </summary>
    private bool _tracksSignature;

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
    /// <param name="ai">The AI settings; without them, or while writing help has no service, there is none.</param>
    /// <param name="timeProvider">The clock; optional.</param>
    public ComposeViewModel(
        IRequestDispatcher dispatcher,
        IDialogService dialogs,
        ILocalizer localizer,
        IReadOnlyList<MailAccount> accounts,
        ComposeRequest request,
        ILogger<ComposeViewModel>? logger = null,
        NameOrder nameOrder = NameOrder.Auto,
        IAiSettings? ai = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(request);
        _dispatcher = dispatcher;
        _dialogs = dialogs;
        _localizer = localizer;
        _inReplyTo = request.InReplyTo;
        _quote = request.Quote;
        _logger = logger;
        _nameOrder = nameOrder;
        _timeProvider = timeProvider ?? TimeProvider.System;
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
        DraftStatus = string.Empty;
        if (request.Draft is { } draft)
        {
            Resume(draft);

            // A draft whose body holds no signature of its account is left as the user wrote it.
            _tracksSignature = _signatureBlock.Length > 0;
        }
        else
        {
            // Added before the baseline is taken, so that an untouched signature is not an unsaved change.
            ApplySignature(SelectedAccount);
            _tracksSignature = true;
        }

        _baselineSnapshot = Snapshot(null);
        if (ai?.Ai.IsAvailable(AiFeature.Writing) == true)
        {
            var source = request is { Mode: ComposeMode.Reply, AccountId: { } account, SourceMessageId: { } message }
                ? ((Guid, Guid)?)(account, message)
                : null;
            Assist = new ComposeAssistViewModel(
                dispatcher, localizer, () => Body, text => Body = text, request.Quote, source, logger, () => _signatureBlock);
        }
    }

    /// <summary>
    /// Puts the signature of an account into the body, replacing the one this window added earlier. Nothing changes
    /// when the user removed or edited that signature, or while the body lives in the HTML editor.
    /// </summary>
    /// <param name="account">The sending account.</param>
    private void ApplySignature(MailAccount? account)
    {
        var block = SignatureText.Block(account?.Signature);
        if (block == _signatureBlock || FormatAsHtml)
        {
            return;
        }

        var parts = ComposeBodyParts.Split(Body, _quote, _signatureBlock);
        if (_signatureBlock.Length > 0 && parts.Signature.Length == 0)
        {
            return;
        }

        Body = ComposeBodyParts.Join(parts.Own, parts.Quote, block);
        _signatureBlock = block;
    }

    /// <summary>
    /// Swaps the signature when the sending account changes.
    /// </summary>
    /// <param name="value">The new sending account.</param>
    partial void OnSelectedAccountChanged(MailAccount? value)
    {
        if (_tracksSignature)
        {
            ApplySignature(value);
        }
    }

    /// <summary>
    /// Gets the writing help, or <see langword="null"/> when it has no AI service.
    /// </summary>
    public ComposeAssistViewModel? Assist { get; }

    /// <summary>
    /// Raised when the window should close; the argument is <see langword="true"/> if the message was sent.
    /// </summary>
    public event EventHandler<bool>? CloseRequested;

    /// <summary>
    /// Raised when a draft save started by <see cref="FlushDraftInBackgroundAsync"/> is over. The argument tells whether
    /// nothing is left unsaved.
    /// </summary>
    public event EventHandler<bool>? DraftFlushCompleted;

    /// <summary>
    /// Gets the save that goes on after the window closed, or <see langword="null"/> if none was started.
    /// </summary>
    public Task? BackgroundFlush { get; private set; }

    /// <summary>
    /// What the rich text editor held when the window started closing, so the save that goes on after the window is gone
    /// does not need the editor. <see langword="null"/> when nothing was captured.
    /// </summary>
    private HtmlEditorContent? _closingHtml;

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
    /// Gets or sets the note about the draft, for example when it was last saved.
    /// </summary>
    [ObservableProperty]
    public partial string DraftStatus { get; set; }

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
            _draftFinished = true;
            await DeleteSavedDraftAsync();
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

                // The sender may have changed while the editor was in use, which could not swap the signature then.
                if (_tracksSignature)
                {
                    ApplySignature(SelectedAccount);
                }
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
    /// Fills the window from a local draft and keeps replacing that draft when saving. Attachments are written to a
    /// temporary folder, because they are attached from files.
    /// </summary>
    /// <param name="draft">The draft to continue writing.</param>
    private void Resume(LocalDraftContent draft)
    {
        var message = draft.Message;
        SelectedAccount = Accounts.FirstOrDefault(a => a.Id == draft.AccountId) ?? SelectedAccount;
        To = string.Join(", ", message.To);
        Cc = string.Join(", ", message.Cc);
        Bcc = string.Join(", ", message.Bcc);
        IsCcBccShown = Cc.Length > 0 || Bcc.Length > 0;
        Subject = message.Subject;
        Body = message.TextBody;
        RecognizeSignature();
        _inReplyTo = message.InReplyTo;
        _draft = DraftReference.ForLocal(draft.Id);
        _draftAccountId = draft.AccountId;

        if (message.Attachments.Count > 0)
        {
            var folder = Path.Combine(Path.GetTempPath(), $"swiftlet-draft-{draft.Id:N}");
            Directory.CreateDirectory(folder);
            foreach (var attachment in message.Attachments)
            {
                var path = UniquePath(folder, attachment.FileName);
                File.WriteAllBytes(path, attachment.Content.ToArray());
                Attachments.Add(new ComposeAttachmentViewModel(path, a => Attachments.Remove(a)));
            }
        }

        if (message.HtmlBody is { } html && HtmlFragmentOf(html) is { } fragment)
        {
            // The editor restores this formatting because the plain text still matches.
            _savedHtml = fragment;
            _savedText = Body;
            FormatAsHtml = true;
        }
    }

    /// <summary>
    /// Makes a path for an attachment of a reopened draft that no other attachment of it uses, because two attachments may
    /// have the same name and an odd name may be empty once the directory part is removed.
    /// </summary>
    /// <param name="folder">The folder the attachments are written to.</param>
    /// <param name="fileName">The name the attachment had.</param>
    /// <returns>A path in <paramref name="folder"/> that does not exist yet.</returns>
    private static string UniquePath(string folder, string fileName)
    {
        var name = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = "attachment";
        }

        var path = Path.Combine(folder, name);
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        for (var number = 2; File.Exists(path); number++)
        {
            path = Path.Combine(folder, $"{stem} ({number}){extension}");
        }

        return path;
    }

    /// <summary>
    /// Takes the content out of a document made by <see cref="ToDocument"/>.
    /// </summary>
    /// <param name="document">The HTML that was sent or saved.</param>
    /// <returns>The fragment the editor held, or <see langword="null"/> if the document was not made here.</returns>
    private static string? HtmlFragmentOf(string document)
    {
        const string Start = "<div style=\"white-space:pre-wrap\">";
        const string End = "</div></body></html>";
        var start = document.IndexOf(Start, StringComparison.Ordinal);
        var end = document.LastIndexOf(End, StringComparison.Ordinal);
        return start < 0 || end < start ? null : document[(start + Start.Length)..end];
    }

    /// <summary>
    /// Gets a value indicating whether the content may have changed since the last saved draft, so closing the window should
    /// try to save one. In HTML mode the editor cannot be read synchronously, so it is always asked at closing; the save then
    /// compares the real content and stores nothing when it did not change.
    /// </summary>
    public bool HasUnsavedDraft => !_draftFinished && !_draftsUnavailable && SelectedAccount is not null
        && (FormatAsHtml || Snapshot(null) != (_savedSnapshot ?? _baselineSnapshot));

    /// <summary>
    /// Gets the identifier of the local draft this window writes, or <see langword="null"/> if it has none.
    /// </summary>
    public Guid? LocalDraftId => _draft?.LocalId;

    /// <summary>
    /// Gets a value indicating whether a draft of this message is stored on the server.
    /// </summary>
    public bool HasSavedDraft => _draft is not null;

    /// <summary>
    /// Saves the message as a draft when it changed since the last save. Called by a timer while the window is open; it
    /// does nothing while another save or a send runs, and never reports an error to the user.
    /// </summary>
    /// <returns>A task that completes when the check, and a save if one was due, is done.</returns>
    public async Task AutoSaveDraftAsync()
    {
        if (IsSending || _draftFinished || _draftsUnavailable || SelectedAccount is null || !await _draftGate.WaitAsync(0))
        {
            return;
        }

        try
        {
            await SaveDraftCoreAsync(showErrors: false);
        }
        finally
        {
            _draftGate.Release();
        }
    }

    /// <summary>
    /// Captures what the rich text editor holds, which is quick and local, so the window can close before the draft is
    /// uploaded: the editor is gone once the window is.
    /// </summary>
    /// <returns><see langword="false"/> if the editor could not be read; otherwise <see langword="true"/>.</returns>
    public async Task<bool> PrepareCloseAsync()
    {
        if (!FormatAsHtml)
        {
            return true;
        }

        try
        {
            _closingHtml = await ReadHtmlContentAsync();
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Closing again goes through without a draft; the message stays in the window for now.
            _logger?.LogWarning(ex, "The rich text editor could not be read for the draft");
            return false;
        }
    }

    /// <summary>
    /// Starts saving the draft after the window was closed and remembers the task in <see cref="BackgroundFlush"/>. A failure
    /// is logged and reported through <see cref="DraftFlushCompleted"/>, because nobody is left to see the status text.
    /// </summary>
    /// <returns>A task that completes when the save is over; it never throws.</returns>
    public Task FlushDraftInBackgroundAsync()
    {
        BackgroundFlush = RunBackgroundFlushAsync();
        return BackgroundFlush;
    }

    /// <summary>
    /// Saves the draft and tells the subscribers how it went.
    /// </summary>
    /// <returns>A task that completes when the save is over.</returns>
    private async Task RunBackgroundFlushAsync()
    {
        var saved = false;
        try
        {
            saved = await FlushDraftAsync();
        }
        catch (Exception ex)
        {
            // Nothing awaits this task, so every failure ends here as a log line.
            _logger?.LogWarning(ex, "The draft could not be saved after the window closed");
        }

        try
        {
            DraftFlushCompleted?.Invoke(this, saved);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "A subscriber of the finished draft save failed");
        }
    }

    /// <summary>
    /// Saves the draft now, waiting for a save in progress. Used when the window closes.
    /// </summary>
    /// <returns><see langword="true"/> if nothing is left unsaved, <see langword="false"/> if saving failed.</returns>
    public async Task<bool> FlushDraftAsync()
    {
        if (_draftFinished || _draftsUnavailable || SelectedAccount is null)
        {
            return true;
        }

        await _draftGate.WaitAsync();
        try
        {
            return await SaveDraftCoreAsync(showErrors: true);
        }
        finally
        {
            _draftGate.Release();
        }
    }

    /// <summary>
    /// Saves the draft when the content changed. The caller holds <see cref="_draftGate"/>.
    /// </summary>
    /// <param name="showErrors">Whether a failure is shown in the status text.</param>
    /// <returns><see langword="false"/> if saving failed; otherwise <see langword="true"/>, also when there was nothing to save.</returns>
    private async Task<bool> SaveDraftCoreAsync(bool showErrors)
    {
        try
        {
            if (_draftFinished)
            {
                // The message was sent or discarded while this save waited for the gate: a new draft would bring it back.
                return true;
            }

            var html = FormatAsHtml ? _closingHtml ?? await ReadHtmlContentAsync() : null;
            var snapshot = Snapshot(html);
            if (snapshot == (_savedSnapshot ?? _baselineSnapshot))
            {
                return true;
            }

            if (IsBlank(html))
            {
                // Everything was deleted again: the stored version would only bring back text the user removed.
                if (_draft is not null)
                {
                    await DiscardStoredDraftAsync();
                    DraftStatus = string.Empty;
                }

                _savedSnapshot = snapshot;
                return true;
            }

            var attachments = new List<OutgoingAttachment>();
            foreach (var attachment in Attachments)
            {
                attachments.Add(new OutgoingAttachment(
                    attachment.FileName, "application/octet-stream", await File.ReadAllBytesAsync(attachment.Path)));
            }

            var message = new OutgoingMessage
            {
                To = RecipientList.Split(To),
                Cc = RecipientList.Split(Cc),
                Bcc = RecipientList.Split(Bcc),
                Subject = Subject,
                TextBody = html?.Text ?? Body,
                HtmlBody = html is null ? null : ToDocument(html.Html),
                Attachments = attachments,
                InReplyTo = _inReplyTo,
            };

            // After switching the sender the old version lives in the other account: it is written fresh here, and the old
            // one removed from where it is once the new one is safe.
            var switched = _draft is not null && _draftAccountId != SelectedAccount!.Id;
            var previous = switched ? null : _draft;
            var reference = await _dispatcher.SendAsync(new SaveDraftCommand(SelectedAccount!.Id, message, previous));
            if (reference is null)
            {
                _draftsUnavailable = true;
                DraftStatus = _localizer["Compose_DraftUnavailable"];
                return true;
            }

            if (switched)
            {
                await DiscardStoredDraftAsync();
            }

            // A draft that cannot be found again (no UID from the server) is never replaced, so saving stops after this one.
            _draftsUnavailable = !reference.CanReplace;
            _draft = reference;
            _draftAccountId = SelectedAccount.Id;
            _savedSnapshot = snapshot;
            var time = _timeProvider.GetLocalNow().ToString("t", CultureInfo.CurrentCulture);
            DraftStatus = reference.LocalId is null
                ? _localizer.Format("Compose_DraftSaved", time)
                : _localizer.Format("Compose_DraftSavedLocal", time);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Saving is a convenience: the message stays in the window and the next attempt tries again.
            _logger?.LogWarning(ex, "The draft could not be saved");
            if (showErrors)
            {
                DraftStatus = _localizer["Compose_DraftFailed"];
            }

            return false;
        }
    }

    /// <summary>
    /// Deletes the stored draft, if any. A failure is only logged, because the draft is then merely left behind. The gate is
    /// taken before the draft is read: a save that is running may have replaced it, and the newest version is the one to go.
    /// </summary>
    /// <returns>A task that completes when the draft is gone or deleting failed.</returns>
    private async Task DeleteSavedDraftAsync()
    {
        await _draftGate.WaitAsync();
        try
        {
            await DiscardStoredDraftAsync();
        }
        finally
        {
            _draftGate.Release();
        }
    }

    /// <summary>
    /// Deletes the stored draft from the account it was saved for. The caller holds <see cref="_draftGate"/>. A failure is
    /// only logged.
    /// </summary>
    /// <returns>A task that completes when the draft is gone or deleting failed.</returns>
    private async Task DiscardStoredDraftAsync()
    {
        if (_draft is not { } draft)
        {
            return;
        }

        try
        {
            await _dispatcher.SendAsync(new DiscardDraftCommand(_draftAccountId, draft));
            _draft = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "The saved draft could not be deleted");
        }
    }

    /// <summary>
    /// Deletes the stored draft after a confirmation and closes the window without saving.
    /// </summary>
    /// <returns>A task that completes when the window was asked to close, or the user declined.</returns>
    [RelayCommand]
    private async Task DiscardAsync()
    {
        if (!await _dialogs.ConfirmAsync(_localizer["Compose_DiscardTitle"], _localizer["Compose_DiscardMessage"], _localizer["Compose_DiscardDraft"]))
        {
            return;
        }

        _draftFinished = true;
        await DeleteSavedDraftAsync();
        CloseRequested?.Invoke(this, false);
    }

    /// <summary>
    /// Describes the content of the message, to tell whether it changed.
    /// </summary>
    /// <param name="html">What the rich text editor holds, or <see langword="null"/> in plain text mode.</param>
    /// <returns>A text that differs whenever the content does.</returns>
    private string Snapshot(HtmlEditorContent? html)
    {
        return string.Join(
            '\u0001',
            SelectedAccount?.Id.ToString() ?? string.Empty,
            To,
            Cc,
            Bcc,
            Subject,
            string.Join('|', Attachments.Select(AttachmentState)),
            html is null ? Body : ContentOf(html));
    }

    /// <summary>
    /// Describes an attachment by its path, size and time of change, so a file edited on disk between two saves counts as a
    /// change.
    /// </summary>
    /// <param name="attachment">The attachment.</param>
    /// <returns>A text that differs whenever the file does.</returns>
    private static string AttachmentState(ComposeAttachmentViewModel attachment)
    {
        var file = new FileInfo(attachment.Path);
        return file.Exists ? $"{attachment.Path}:{file.Length}:{file.LastWriteTimeUtc.Ticks}" : $"{attachment.Path}:missing";
    }

    /// <summary>
    /// Describes what the rich text editor holds like plain text is described when it has no formatting, so switching an
    /// untouched message to HTML does not look like a change.
    /// </summary>
    /// <param name="html">What the editor holds.</param>
    /// <returns>The text, followed by the HTML only when it has formatting.</returns>
    private static string ContentOf(HtmlEditorContent html)
    {
        return html.Html == PlainTextHtml.FromPlainText(html.Text) ? html.Text : $"{html.Text}\u0002{html.Html}";
    }

    /// <summary>
    /// Gets a value indicating whether nothing has been written yet, so there is no draft worth keeping.
    /// </summary>
    /// <param name="html">What the rich text editor holds, or <see langword="null"/> in plain text mode.</param>
    /// <returns><see langword="true"/> if every field, the text and the attachments are empty.</returns>
    private bool IsBlank(HtmlEditorContent? html)
    {
        return string.IsNullOrWhiteSpace(To) && string.IsNullOrWhiteSpace(Cc) && string.IsNullOrWhiteSpace(Bcc)
            && string.IsNullOrWhiteSpace(Subject) && Attachments.Count == 0
            && string.IsNullOrWhiteSpace(WithoutSignature(html?.Text ?? Body));
    }

    /// <summary>
    /// Removes the signature the window added from a text, so a message holding nothing else counts as empty.
    /// </summary>
    /// <param name="text">The body.</param>
    /// <returns>The text without the signature block; unchanged if it holds none.</returns>
    private string WithoutSignature(string text)
    {
        var parts = ComposeBodyParts.Split(text, _quote, _signatureBlock);
        return parts.Signature.Length == 0 ? text : ComposeBodyParts.Join(parts.Own, parts.Quote);
    }

    /// <summary>
    /// Remembers the signature block of the sending account when a resumed draft already ends with it, so a later change
    /// of the sender swaps it like in a new window.
    /// </summary>
    private void RecognizeSignature()
    {
        var block = SignatureText.Block(SelectedAccount?.Signature);
        if (block.Length > 0 && ComposeBodyParts.Split(Body, _quote, block).Signature.Length > 0)
        {
            _signatureBlock = block;
        }
    }

    /// <summary>
    /// Lets the user pick files and adds them as attachments.
    /// </summary>
    /// <returns>A task that completes when the files have been added.</returns>
    [RelayCommand]
    private async Task AddAttachmentsAsync()
    {
        AddAttachmentPaths(await _dialogs.PickFilesAsync());
    }

    /// <summary>
    /// Adds files as attachments, for example the ones dropped onto the window. Files already attached are skipped;
    /// folders and files that no longer exist are refused and reported in <see cref="ErrorMessage"/>.
    /// </summary>
    /// <param name="paths">The full paths of the files; null stands for an item without a local path.</param>
    /// <returns>The number of paths that were refused.</returns>
    public int AddAttachmentPaths(IEnumerable<string?> paths)
    {
        var refused = 0;
        foreach (var path in paths)
        {
            if (path is null || !File.Exists(path))
            {
                refused++;
                continue;
            }

            if (Attachments.All(a => a.Path != path))
            {
                Attachments.Add(new ComposeAttachmentViewModel(path, a => Attachments.Remove(a)));
            }
        }

        if (refused > 0)
        {
            ErrorMessage = _localizer.Format("Compose_AttachmentMissing", refused);
        }

        return refused;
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
