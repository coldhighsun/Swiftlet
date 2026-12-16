namespace Swiftlet.Application.Sync;

/// <summary>
/// Event data raised after an account finished a synchronization.
/// </summary>
/// <param name="accountId">The account identifier.</param>
/// <param name="newMessages">The number of newly cached messages.</param>
public sealed class AccountSyncedEventArgs(Guid accountId, int newMessages) : EventArgs
{
    /// <summary>
    /// Gets the account identifier.
    /// </summary>
    public Guid AccountId { get; } = accountId;

    /// <summary>
    /// Gets the number of newly cached messages.
    /// </summary>
    public int NewMessages { get; } = newMessages;
}

/// <summary>
/// What a notification shows about a newly arrived message.
/// </summary>
/// <param name="FromName">The sender's display name; may be empty.</param>
/// <param name="FromAddress">The sender's address.</param>
/// <param name="Subject">The subject; may be empty.</param>
/// <param name="SentAt">When the message was sent.</param>
/// <param name="MessageId">The identifier of the cached message.</param>
/// <param name="FolderId">The folder the message arrived in.</param>
/// <param name="Preview">The beginning of the message text on one line; may be empty.</param>
/// <param name="Excerpt">A longer, multi-line beginning of the message text (see <see cref="MailExcerpt"/>); may be empty.</param>
/// <param name="Attachments">The file names of the attachments; may be <see langword="null"/> for none.</param>
/// <param name="VerificationCode">The verification code found in the message (see <see cref="VerificationCodeExtractor"/>); <see langword="null"/> for none.</param>
public sealed record NewMailSummary(
    string FromName,
    string FromAddress,
    string Subject,
    DateTimeOffset SentAt,
    Guid MessageId,
    Guid FolderId,
    string Preview,
    string Excerpt = "",
    IReadOnlyList<string>? Attachments = null,
    string? VerificationCode = null)
{
    /// <summary>
    /// Prints the members for <see cref="object.ToString"/> without the text excerpt, the file names and the code, so a summary
    /// that is logged by mistake does not leak the content of the mail.
    /// </summary>
    /// <param name="builder">The builder that receives the text.</param>
    /// <returns><see langword="true"/> if members were printed.</returns>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("MessageId = ").Append(MessageId).Append(", FolderId = ").Append(FolderId);
        return true;
    }
}

/// <summary>
/// Event data raised when unread mail arrived in the inbox of an account.
/// </summary>
/// <param name="accountId">The account identifier.</param>
/// <param name="accountAddress">The email address of the account.</param>
/// <param name="messages">The new messages; never empty.</param>
public sealed class NewMailEventArgs(Guid accountId, string accountAddress, IReadOnlyList<NewMailSummary> messages) : EventArgs
{
    /// <summary>
    /// Gets the account identifier.
    /// </summary>
    public Guid AccountId { get; } = accountId;

    /// <summary>
    /// Gets the email address of the account.
    /// </summary>
    public string AccountAddress { get; } = accountAddress;

    /// <summary>
    /// Gets the new messages.
    /// </summary>
    public IReadOnlyList<NewMailSummary> Messages { get; } = messages;
}

/// <summary>
/// Event data raised after a message was sent.
/// </summary>
/// <param name="accountId">The sending account.</param>
public sealed class MessageSentEventArgs(Guid accountId) : EventArgs
{
    /// <summary>
    /// Gets the sending account.
    /// </summary>
    public Guid AccountId { get; } = accountId;
}

/// <summary>
/// Event data raised while the history of an account is downloaded in the background.
/// </summary>
/// <param name="accountId">The account identifier.</param>
/// <param name="downloaded">The number of history messages downloaded so far in the current pass.</param>
/// <param name="finished">Whether the pass is over (everything downloaded, or the pass ended early).</param>
/// <param name="folderName">The folder being downloaded, or <see langword="null"/> when the report is not about a folder (for example the final one).</param>
/// <param name="remaining">How many older messages the folder still holds on the server.</param>
public sealed class BackfillProgressEventArgs(Guid accountId, int downloaded, bool finished, string? folderName = null, int remaining = 0) : EventArgs
{
    /// <summary>
    /// Gets the account identifier.
    /// </summary>
    public Guid AccountId { get; } = accountId;

    /// <summary>
    /// Gets the number of history messages downloaded so far in the current pass.
    /// </summary>
    public int Downloaded { get; } = downloaded;

    /// <summary>
    /// Gets a value indicating whether the pass is over.
    /// </summary>
    public bool Finished { get; } = finished;

    /// <summary>
    /// Gets the full name of the folder being downloaded, or <see langword="null"/> when the report is not about a folder.
    /// </summary>
    public string? FolderName { get; } = folderName;

    /// <summary>
    /// Gets how many older messages the folder still holds on the server.
    /// </summary>
    public int Remaining { get; } = remaining;
}

/// <summary>
/// Event data raised while messages are deleted on the server in the background.
/// </summary>
/// <param name="accountId">The account identifier.</param>
/// <param name="deleted">The number of messages deleted so far in the current run.</param>
/// <param name="remaining">How many messages are still waiting.</param>
/// <param name="finished">Whether the current run is over.</param>
/// <param name="error">Why deleting failed, or <see langword="null"/> while all is well.</param>
/// <param name="willRetry">Whether the failed deletion stays pending and is attempted again.</param>
/// <param name="folderToCheckId">A moved-to folder that must be synchronized now, or <see langword="null"/>.</param>
public sealed class DeletionProgressEventArgs(Guid accountId, int deleted, int remaining, bool finished, string? error = null, bool willRetry = false, Guid? folderToCheckId = null) : EventArgs
{
    /// <summary>
    /// Gets the folder messages were moved to that could not be updated locally and should be synchronized now, or <see langword="null"/>.
    /// </summary>
    public Guid? FolderToCheckId { get; } = folderToCheckId;

    /// <summary>
    /// Gets the account identifier.
    /// </summary>
    public Guid AccountId { get; } = accountId;

    /// <summary>
    /// Gets the number of messages deleted so far in the current run.
    /// </summary>
    public int Deleted { get; } = deleted;

    /// <summary>
    /// Gets how many messages are still waiting.
    /// </summary>
    public int Remaining { get; } = remaining;

    /// <summary>
    /// Gets a value indicating whether the current run is over.
    /// </summary>
    public bool Finished { get; } = finished;

    /// <summary>
    /// Gets why deleting failed, or <see langword="null"/> while all is well.
    /// </summary>
    public string? Error { get; } = error;

    /// <summary>
    /// Gets a value indicating whether the failed deletion stays pending and is attempted again; when <see langword="false"/>
    /// together with an <see cref="Error"/>, the messages are visible again.
    /// </summary>
    public bool WillRetry { get; } = willRetry;
}

/// <summary>
/// Event data raised when the synchronization status of an account changed.
/// </summary>
/// <param name="accountId">The account identifier.</param>
public sealed class SyncStatusChangedEventArgs(Guid accountId) : EventArgs
{
    /// <summary>
    /// Gets the account identifier.
    /// </summary>
    public Guid AccountId { get; } = accountId;
}

/// <summary>
/// Event data raised while the automatic classification of new mail works on a batch.
/// </summary>
/// <param name="total">How many messages the batch has.</param>
/// <param name="finished">Whether the batch is over, however it ended.</param>
public sealed class AutoClassifyProgressEventArgs(int total, bool finished) : EventArgs
{
    /// <summary>
    /// Gets how many messages the batch has.
    /// </summary>
    public int Total { get; } = total;

    /// <summary>
    /// Gets a value indicating whether the batch is over.
    /// </summary>
    public bool Finished { get; } = finished;
}

/// <summary>
/// Notifies subscribers about completed synchronizations.
/// </summary>
public interface ISyncEvents
{
    /// <summary>
    /// Raised after an account was synchronized. May be raised on a background thread.
    /// </summary>
    event EventHandler<AccountSyncedEventArgs>? AccountSynced;

    /// <summary>
    /// Raised after every message the background history download stores and when a history pass ends. May be raised on a background thread.
    /// </summary>
    event EventHandler<BackfillProgressEventArgs>? BackfillProgressed;

    /// <summary>
    /// Raised while the background deletion works through pending messages. May be raised on a background thread.
    /// </summary>
    event EventHandler<DeletionProgressEventArgs>? DeletionProgressed;

    /// <summary>
    /// Raised after a message was delivered. May be raised on a background thread.
    /// </summary>
    event EventHandler<MessageSentEventArgs>? MessageSent;

    /// <summary>
    /// Raised when a sync stored unread mail that newly arrived in an inbox. May be raised on a background thread.
    /// </summary>
    event EventHandler<NewMailEventArgs>? NewMailArrived;

    /// <summary>
    /// Raised when a sync of an account started or ended, successfully or not. May be raised on a background thread.
    /// </summary>
    event EventHandler<SyncStatusChangedEventArgs>? SyncStatusChanged;

    /// <summary>
    /// Raised when the automatic classification starts or ends a batch. May be raised on a background thread.
    /// </summary>
    event EventHandler<AutoClassifyProgressEventArgs>? AutoClassifyProgressed;
}

/// <summary>
/// The default <see cref="ISyncEvents"/> implementation, which the sync handler raises events on.
/// </summary>
public sealed class SyncEvents : ISyncEvents
{
    /// <inheritdoc />
    public event EventHandler<AccountSyncedEventArgs>? AccountSynced;

    /// <inheritdoc />
    public event EventHandler<BackfillProgressEventArgs>? BackfillProgressed;

    /// <inheritdoc />
    public event EventHandler<DeletionProgressEventArgs>? DeletionProgressed;

    /// <inheritdoc />
    public event EventHandler<MessageSentEventArgs>? MessageSent;

    /// <inheritdoc />
    public event EventHandler<NewMailEventArgs>? NewMailArrived;

    /// <inheritdoc />
    public event EventHandler<SyncStatusChangedEventArgs>? SyncStatusChanged;

    /// <inheritdoc />
    public event EventHandler<AutoClassifyProgressEventArgs>? AutoClassifyProgressed;

    /// <summary>
    /// Raises <see cref="SyncStatusChanged"/>; a failing subscriber never affects the sync or the other subscribers.
    /// </summary>
    /// <param name="accountId">The account identifier.</param>
    public void RaiseSyncStatusChanged(Guid accountId)
    {
        var handlers = SyncStatusChanged;
        if (handlers is null)
        {
            return;
        }

        var args = new SyncStatusChangedEventArgs(accountId);
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<SyncStatusChangedEventArgs>>())
        {
            try
            {
                handler(this, args);
            }
#pragma warning disable CA1031 // Subscribers are arbitrary UI code; one failing must not break the sync or the other subscribers.
            catch (Exception)
#pragma warning restore CA1031
            {
                // Intentionally ignored, as in RaiseAccountSynced.
            }
        }
    }

    /// <summary>
    /// Raises <see cref="NewMailArrived"/>; a failing subscriber never affects the sync or the other subscribers.
    /// </summary>
    /// <param name="args">The event data.</param>
    public void RaiseNewMailArrived(NewMailEventArgs args)
    {
        var handlers = NewMailArrived;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<NewMailEventArgs>>())
        {
            try
            {
                handler(this, args);
            }
#pragma warning disable CA1031 // Subscribers are arbitrary UI code; one failing must not break the sync or the other subscribers.
            catch (Exception)
#pragma warning restore CA1031
            {
                // Intentionally ignored, as in RaiseAccountSynced.
            }
        }
    }

    /// <summary>
    /// Raises <see cref="MessageSent"/>; a failing subscriber never affects the send or the other subscribers.
    /// </summary>
    /// <param name="accountId">The sending account.</param>
    public void RaiseMessageSent(Guid accountId)
    {
        var handlers = MessageSent;
        if (handlers is null)
        {
            return;
        }

        var args = new MessageSentEventArgs(accountId);
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<MessageSentEventArgs>>())
        {
            try
            {
                handler(this, args);
            }
#pragma warning disable CA1031 // Subscribers are arbitrary UI code; a delivered message must not be reported as a send failure.
            catch (Exception)
#pragma warning restore CA1031
            {
                // Intentionally ignored, as in RaiseAccountSynced.
            }
        }
    }

    /// <summary>
    /// Raises <see cref="DeletionProgressed"/>; a failing subscriber never affects the deletion or the other subscribers.
    /// </summary>
    /// <param name="args">The event data.</param>
    public void RaiseDeletionProgressed(DeletionProgressEventArgs args)
    {
        var handlers = DeletionProgressed;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<DeletionProgressEventArgs>>())
        {
            try
            {
                handler(this, args);
            }
#pragma warning disable CA1031 // Subscribers are arbitrary UI code; one failing must not break the deletion or the other subscribers.
            catch (Exception)
#pragma warning restore CA1031
            {
                // Intentionally ignored, as in RaiseAccountSynced.
            }
        }
    }

    /// <summary>
    /// Raises <see cref="BackfillProgressed"/>; a failing subscriber never affects the backfill or the other subscribers.
    /// </summary>
    /// <param name="accountId">The account identifier.</param>
    /// <param name="downloaded">The number of history messages downloaded so far in the current pass.</param>
    /// <param name="finished">Whether the pass is over.</param>
    /// <param name="folderName">The folder being downloaded, if the report is about one.</param>
    /// <param name="remaining">How many older messages the folder still holds on the server.</param>
    public void RaiseBackfillProgressed(Guid accountId, int downloaded, bool finished, string? folderName = null, int remaining = 0)
    {
        var handlers = BackfillProgressed;
        if (handlers is null)
        {
            return;
        }

        var args = new BackfillProgressEventArgs(accountId, downloaded, finished, folderName, remaining);
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<BackfillProgressEventArgs>>())
        {
            try
            {
                handler(this, args);
            }
#pragma warning disable CA1031 // Subscribers are arbitrary UI code; one failing must not break the backfill or the other subscribers.
            catch (Exception)
#pragma warning restore CA1031
            {
                // Intentionally ignored, as in RaiseAccountSynced.
            }
        }
    }

    /// <summary>
    /// Raises <see cref="AccountSynced"/>; a failing subscriber never affects the sync or the other subscribers.
    /// </summary>
    /// <param name="accountId">The account identifier.</param>
    /// <param name="newMessages">The number of newly cached messages.</param>
    public void RaiseAccountSynced(Guid accountId, int newMessages)
    {
        var handlers = AccountSynced;
        if (handlers is null)
        {
            return;
        }

        var args = new AccountSyncedEventArgs(accountId, newMessages);
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<AccountSyncedEventArgs>>())
        {
            try
            {
                handler(this, args);
            }
#pragma warning disable CA1031 // Subscribers are arbitrary UI code; one failing must not break the sync or the other subscribers.
            catch (Exception)
#pragma warning restore CA1031
            {
                // Intentionally ignored: no logger is available in this layer-neutral type, and a subscriber bug must not fail a completed sync.
            }
        }
    }

    /// <summary>
    /// Raises <see cref="AutoClassifyProgressed"/>; a failing subscriber never affects the classification.
    /// </summary>
    /// <param name="total">How many messages the batch has.</param>
    /// <param name="finished">Whether the batch is over.</param>
    public void RaiseAutoClassifyProgressed(int total, bool finished)
    {
        var handlers = AutoClassifyProgressed;
        if (handlers is null)
        {
            return;
        }

        var args = new AutoClassifyProgressEventArgs(total, finished);
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<AutoClassifyProgressEventArgs>>())
        {
            try
            {
                handler(this, args);
            }
#pragma warning disable CA1031 // Subscribers are arbitrary UI code; one failing must not break the classification.
            catch (Exception)
#pragma warning restore CA1031
            {
                // Intentionally ignored, as in RaiseAccountSynced.
            }
        }
    }
}
