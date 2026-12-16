using Swiftlet.Application.Sending;
using Swiftlet.Application.Accounts;
using Swiftlet.Domain.Messages;
using Swiftlet.Domain.Labels;
using Swiftlet.Desktop.ViewModels;
using Swiftlet.Desktop.ViewModels.Main;
using Swiftlet.Domain.Accounts;
using Swiftlet.Domain.Folders;

namespace Swiftlet.Desktop.Services;

/// <summary>
/// The kind of compose window to open.
/// </summary>
public enum ComposeMode
{
    /// <summary>
    /// A new, empty message.
    /// </summary>
    New = 0,

    /// <summary>
    /// A reply to a message.
    /// </summary>
    Reply = 1,

    /// <summary>
    /// A forward of a message.
    /// </summary>
    Forward = 2,
}

/// <summary>
/// Values used to pre-fill a compose window.
/// </summary>
/// <param name="Mode">The compose mode.</param>
/// <param name="AccountId">The account to send from by default, if known.</param>
/// <param name="To">The initial recipient list.</param>
/// <param name="Subject">The initial subject.</param>
/// <param name="Body">The initial body.</param>
/// <param name="InReplyTo">The Message-ID being replied to, if any.</param>
/// <param name="Quote">The quoted or forwarded part at the end of the body, if any.</param>
/// <param name="SourceMessageId">The message being replied to, owned by <paramref name="AccountId"/>, if any.</param>
/// <param name="Draft">A local draft to continue writing; the other values are then ignored.</param>
public sealed record ComposeRequest(
    ComposeMode Mode,
    Guid? AccountId,
    string To,
    string Subject,
    string Body,
    string? InReplyTo,
    string Quote = "",
    Guid? SourceMessageId = null,
    LocalDraftContent? Draft = null);

/// <summary>
/// An address the contacts window is opened for.
/// </summary>
/// <param name="Name">The name that came with the address; may be empty.</param>
/// <param name="Address">The address.</param>
public sealed record ContactsRequest(string Name, string Address);

/// <summary>
/// What the user chose to do next when closing the contacts window; at most one of the two is set.
/// </summary>
/// <param name="WriteTo">The recipient to write a new message to.</param>
/// <param name="Correspondents">The addresses of the person whose messages should be listed.</param>
public sealed record ContactsResult(string? WriteTo = null, IReadOnlyList<string>? Correspondents = null);

/// <summary>
/// Windows and pickers the view models need, abstracted so they can be tested without a UI.
/// </summary>
public interface IDialogService
{
    /// <summary>
    /// Asks the user to confirm an action.
    /// </summary>
    /// <param name="title">The dialog title.</param>
    /// <param name="message">The question shown to the user.</param>
    /// <param name="okText">The text of the confirming button.</param>
    /// <returns><see langword="true"/> if the user confirmed.</returns>
    Task<bool> ConfirmAsync(string title, string message, string okText);

    /// <summary>
    /// Raised when a compose window has closed, so lists of drafts can be refreshed.
    /// </summary>
    event EventHandler? ComposeClosed;

    /// <summary>
    /// Raised when the draft of a compose window that was already closed could not be saved.
    /// </summary>
    event EventHandler? DraftSaveFailed;

    /// <summary>
    /// Gets a value indicating whether drafts of closed compose windows are still being saved.
    /// </summary>
    bool HasPendingDraftSaves { get; }

    /// <summary>
    /// Waits until the drafts of closed compose windows are saved, at most for the given time.
    /// </summary>
    /// <param name="timeout">The longest time to wait.</param>
    /// <returns>A task that completes when all are saved or the time is up.</returns>
    Task WaitForPendingDraftSavesAsync(TimeSpan timeout);

    /// <summary>
    /// Shows the add-account dialog.
    /// </summary>
    /// <returns><see langword="true"/> if an account was added.</returns>
    Task<bool> ShowAddAccountAsync();

    /// <summary>
    /// Shows the settings dialog of an account.
    /// </summary>
    /// <param name="account">The account to edit.</param>
    /// <param name="folders">The cached folders of the account.</param>
    /// <returns>What was saved, or <see langword="null"/> if the dialog was cancelled.</returns>
    Task<UpdateAccountResult?> ShowEditAccountAsync(MailAccount account, IReadOnlyList<MailFolder> folders);

    /// <summary>
    /// Shows the settings dialog.
    /// </summary>
    /// <returns>A task that completes when the dialog has been closed.</returns>
    Task ShowSettingsAsync();

    /// <summary>
    /// Shows the settings dialog on its about page.
    /// </summary>
    /// <returns>A task that completes when the dialog has been closed.</returns>
    Task ShowAboutAsync();

    /// <summary>
    /// Gets a value indicating whether a window is open whose content would be lost if the application quit (writing mail, contacts).
    /// </summary>
    bool HasUnsavedWorkWindows { get; }

    /// <summary>
    /// Shows the window offering the newer version that was found, or brings the open one to the front.
    /// </summary>
    /// <returns>A task that completes when the window has closed.</returns>
    Task ShowUpdateAsync();

    /// <summary>
    /// Shows the label manager dialog.
    /// </summary>
    /// <returns>A task that completes when the dialog has been closed.</returns>
    Task ShowLabelManagerAsync();

    /// <summary>
    /// Shows the dialog that edits one label, or renames one group of the label tree.
    /// </summary>
    /// <param name="name">The current name, or the path of the group.</param>
    /// <param name="color">The current color as <c>#RRGGBB</c>; <see langword="null"/> to rename a group, which has no color.</param>
    /// <returns>What the user saved, or <see langword="null"/> if the dialog was cancelled.</returns>
    Task<LabelEdit?> ShowEditLabelAsync(string name, string? color);

    /// <summary>
    /// Shows the dialog that adds or changes an AI service.
    /// </summary>
    /// <param name="profileId">The service to change, or <see langword="null"/> to add one.</param>
    /// <returns><see langword="true"/> if the service was saved.</returns>
    Task<bool> ShowAiProfileAsync(Guid? profileId);

    /// <summary>
    /// Shows the dialog that suggests labels for messages and applies what the user keeps ticked.
    /// </summary>
    /// <param name="messages">The messages.</param>
    /// <param name="labels">The existing labels.</param>
    /// <returns>True if something was changed.</returns>
    Task<bool> ShowClassifyAsync(IReadOnlyList<MailMessage> messages, IReadOnlyList<Label> labels);

    /// <summary>
    /// Shows the contacts dialog.
    /// </summary>
    /// <param name="request">An address to show or add, or <see langword="null"/>.</param>
    /// <returns>The recipient the user chose to write to, or <see langword="null"/>.</returns>
    Task<ContactsResult?> ShowContactsAsync(ContactsRequest? request);

    /// <summary>
    /// Asks the user to pick a contact file (vCard or CSV) to import.
    /// </summary>
    /// <returns>The chosen path, or <see langword="null"/> if cancelled.</returns>
    Task<string?> PickContactFileAsync();

    /// <summary>
    /// Opens the window showing one message, or brings the one already open for this view model to the front.
    /// </summary>
    /// <param name="viewModel">The content of the window; it is detached when the window closes.</param>
    void ShowMessage(MessageWindowViewModel viewModel);

    /// <summary>
    /// Opens a compose window.
    /// </summary>
    /// <param name="accounts">The accounts that can send.</param>
    /// <param name="request">The initial values.</param>
    /// <returns>A task that completes when the window has been opened.</returns>
    Task ShowComposeAsync(IReadOnlyList<MailAccount> accounts, ComposeRequest request);

    /// <summary>
    /// Tells whether a compose window is open on a local draft.
    /// </summary>
    /// <param name="id">The identifier of the local draft.</param>
    /// <returns><see langword="true"/> if a window writes that draft.</returns>
    bool IsLocalDraftOpen(Guid id);

    /// <summary>
    /// Asks the user where to save a file.
    /// </summary>
    /// <param name="suggestedFileName">The suggested file name.</param>
    /// <returns>The chosen path, or <see langword="null"/> if cancelled.</returns>
    Task<string?> PickSavePathAsync(string suggestedFileName);

    /// <summary>
    /// Asks the user to pick files to attach.
    /// </summary>
    /// <returns>The chosen paths; empty if cancelled.</returns>
    Task<IReadOnlyList<string>> PickFilesAsync();

    /// <summary>
    /// Shows an HTML message body in the system browser with remote content blocked.
    /// </summary>
    /// <param name="html">The HTML body.</param>
    void ShowHtmlInBrowser(string html);

    /// <summary>
    /// Puts a text on the clipboard.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>A task that completes when the text has been copied.</returns>
    Task CopyTextAsync(string text);

    /// <summary>
    /// Opens a folder in the file manager of the system.
    /// </summary>
    /// <param name="path">The folder.</param>
    /// <returns><see langword="true"/> if the system accepted the request.</returns>
    Task<bool> OpenFolderAsync(string path);

    /// <summary>
    /// Opens an attachment with the program the system uses for its type, through a temporary file.
    /// </summary>
    /// <param name="fileName">The file name.</param>
    /// <param name="content">The file content.</param>
    /// <returns><see langword="true"/> when the system accepted the request.</returns>
    Task<bool> OpenAttachmentAsync(string fileName, ReadOnlyMemory<byte> content);
}
