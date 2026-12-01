using Mediator;
using Swiftlet.Application.Logging;
using Swiftlet.Application.Messages;
using Swiftlet.Domain.Accounts;
using Swiftlet.Domain.Folders;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Application.Queries;

/// <summary>
/// Gets all configured accounts.
/// </summary>
public sealed record GetAccountsQuery : IQuery<IReadOnlyList<MailAccount>>;

/// <summary>
/// Handles <see cref="GetAccountsQuery"/>.
/// </summary>
/// <param name="accounts">The account repository.</param>
public sealed class GetAccountsQueryHandler(IAccountRepository accounts)
    : IQueryHandler<GetAccountsQuery, IReadOnlyList<MailAccount>>
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<MailAccount>> Handle(GetAccountsQuery query, CancellationToken cancellationToken)
    {
        return await accounts.GetAllAsync(cancellationToken);
    }
}

/// <summary>
/// Gets the folders of an account.
/// </summary>
/// <param name="AccountId">The account identifier.</param>
public sealed record GetFoldersQuery(Guid AccountId) : IQuery<IReadOnlyList<MailFolder>>, IAccountRequest;

/// <summary>
/// Handles <see cref="GetFoldersQuery"/>.
/// </summary>
/// <param name="folders">The folder repository.</param>
public sealed class GetFoldersQueryHandler(IFolderRepository folders)
    : IQueryHandler<GetFoldersQuery, IReadOnlyList<MailFolder>>
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<MailFolder>> Handle(GetFoldersQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return await folders.GetByAccountAsync(query.AccountId, cancellationToken);
    }
}

/// <summary>
/// Gets a page of messages of a folder, newest first.
/// </summary>
/// <param name="AccountId">The account that owns the folder.</param>
/// <param name="FolderId">The folder identifier.</param>
/// <param name="Skip">The number of messages to skip.</param>
/// <param name="Take">The maximum number of messages to return.</param>
public sealed record GetMessagesQuery(Guid AccountId, Guid FolderId, int Skip, int Take) : IQuery<IReadOnlyList<MailMessage>>, IFolderRequest, ILogDetails
{
    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        return $"skip {Skip}, take {Take}";
    }
}

/// <summary>
/// Handles <see cref="GetMessagesQuery"/>.
/// </summary>
/// <param name="messages">The message repository.</param>
public sealed class GetMessagesQueryHandler(IMessageRepository messages)
    : IQueryHandler<GetMessagesQuery, IReadOnlyList<MailMessage>>
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<MailMessage>> Handle(GetMessagesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return await messages.GetByFolderAsync(query.AccountId, query.FolderId, query.Skip, query.Take, cancellationToken);
    }
}

/// <summary>
/// Counts the unread cached messages of an account per folder.
/// </summary>
/// <param name="AccountId">The account.</param>
public sealed record GetUnreadCountsQuery(Guid AccountId) : IQuery<IReadOnlyDictionary<Guid, int>>, IAccountRequest;

/// <summary>
/// Handles <see cref="GetUnreadCountsQuery"/>.
/// </summary>
/// <param name="messages">The message repository.</param>
public sealed class GetUnreadCountsQueryHandler(IMessageRepository messages)
    : IQueryHandler<GetUnreadCountsQuery, IReadOnlyDictionary<Guid, int>>
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<Guid, int>> Handle(GetUnreadCountsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return await messages.CountUnreadByFolderAsync(query.AccountId, cancellationToken);
    }
}

/// <summary>
/// Gets the message counts of the labels.
/// </summary>
public sealed record GetLabelStatsQuery : IQuery<LabelStats>;

/// <summary>
/// Handles <see cref="GetLabelStatsQuery"/>.
/// </summary>
/// <param name="messages">The message repository.</param>
public sealed class GetLabelStatsQueryHandler(IMessageRepository messages) : IQueryHandler<GetLabelStatsQuery, LabelStats>
{
    /// <inheritdoc />
    public async ValueTask<LabelStats> Handle(GetLabelStatsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return new LabelStats(await messages.GetLabeledMessageStatesAsync(cancellationToken));
    }
}

/// <summary>
/// Counts the cached messages of an account per folder.
/// </summary>
/// <param name="AccountId">The account.</param>
public sealed record GetFolderMessageCountsQuery(Guid AccountId) : IQuery<IReadOnlyList<FolderMessageCount>>;

/// <summary>
/// Handles <see cref="GetFolderMessageCountsQuery"/>.
/// </summary>
/// <param name="messages">The message repository.</param>
public sealed class GetFolderMessageCountsQueryHandler(IMessageRepository messages)
    : IQueryHandler<GetFolderMessageCountsQuery, IReadOnlyList<FolderMessageCount>>
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<FolderMessageCount>> Handle(GetFolderMessageCountsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return await messages.CountByFolderAsync(query.AccountId, cancellationToken);
    }
}

/// <summary>
/// Gets a page of the unified inbox (the Inbox folders of all accounts), newest first.
/// </summary>
/// <param name="Skip">The number of messages to skip.</param>
/// <param name="Take">The maximum number of messages to return.</param>
public sealed record GetUnifiedInboxQuery(int Skip, int Take) : IQuery<IReadOnlyList<MailMessage>>, ILogDetails
{
    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        return $"skip {Skip}, take {Take}";
    }
}

/// <summary>
/// Handles <see cref="GetUnifiedInboxQuery"/>.
/// </summary>
/// <param name="messages">The message repository.</param>
public sealed class GetUnifiedInboxQueryHandler(IMessageRepository messages)
    : IQueryHandler<GetUnifiedInboxQuery, IReadOnlyList<MailMessage>>
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<MailMessage>> Handle(GetUnifiedInboxQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return await messages.GetUnifiedInboxAsync(query.Skip, query.Take, cancellationToken);
    }
}

/// <summary>
/// Gets a page of the messages carrying a label, newest first.
/// </summary>
/// <param name="LabelId">The label identifier.</param>
/// <param name="Skip">The number of messages to skip.</param>
/// <param name="Take">The maximum number of messages to return.</param>
public sealed record GetMessagesByLabelQuery(Guid LabelId, int Skip, int Take) : IQuery<IReadOnlyList<MailMessage>>, ILogDetails
{
    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return $"label {names.Label(LabelId)}, skip {Skip}, take {Take}";
    }
}

/// <summary>
/// Handles <see cref="GetMessagesByLabelQuery"/>.
/// </summary>
/// <param name="messages">The message repository.</param>
public sealed class GetMessagesByLabelQueryHandler(IMessageRepository messages)
    : IQueryHandler<GetMessagesByLabelQuery, IReadOnlyList<MailMessage>>
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<MailMessage>> Handle(GetMessagesByLabelQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return await messages.GetByLabelAsync(query.LabelId, query.Skip, query.Take, cancellationToken);
    }
}

/// <summary>
/// Gets a page of the messages marked with a priority, across all accounts, newest first.
/// </summary>
/// <param name="Priority">The priority.</param>
/// <param name="Skip">The number of messages to skip.</param>
/// <param name="Take">The maximum number of messages to return.</param>
public sealed record GetMessagesByPriorityQuery(MessagePriority Priority, int Skip, int Take) : IQuery<IReadOnlyList<MailMessage>>, ILogDetails
{
    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        return $"priority {Priority}, skip {Skip}, take {Take}";
    }
}

/// <summary>
/// Handles <see cref="GetMessagesByPriorityQuery"/>.
/// </summary>
/// <param name="messages">The message repository.</param>
public sealed class GetMessagesByPriorityQueryHandler(IMessageRepository messages)
    : IQueryHandler<GetMessagesByPriorityQuery, IReadOnlyList<MailMessage>>
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<MailMessage>> Handle(GetMessagesByPriorityQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return await messages.GetByPriorityAsync(query.Priority, query.Skip, query.Take, cancellationToken);
    }
}

/// <summary>
/// Counts the unread messages marked with a priority, across all accounts.
/// </summary>
public sealed record GetPriorityUnreadCountsQuery : IQuery<IReadOnlyDictionary<MessagePriority, int>>;

/// <summary>
/// Handles <see cref="GetPriorityUnreadCountsQuery"/>.
/// </summary>
/// <param name="messages">The message repository.</param>
public sealed class GetPriorityUnreadCountsQueryHandler(IMessageRepository messages)
    : IQueryHandler<GetPriorityUnreadCountsQuery, IReadOnlyDictionary<MessagePriority, int>>
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<MessagePriority, int>> Handle(
        GetPriorityUnreadCountsQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return await messages.CountUnreadByPriorityAsync(cancellationToken);
    }
}

/// <summary>
/// Searches cached messages.
/// </summary>
/// <param name="Criteria">The search conditions.</param>
/// <param name="Skip">The number of results to skip.</param>
/// <param name="Take">The maximum number of results.</param>
public sealed record SearchMessagesQuery(MessageSearchCriteria Criteria, int Skip, int Take) : IQuery<IReadOnlyList<MailMessage>>, ILogDetails
{
    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var scope = Criteria.AccountId is { } account ? names.Account(account) : "all accounts";
        if (Criteria.FolderId is { } folder)
        {
            scope = $"{scope}, folder {names.Folder(folder)}";
        }

        // Only the names of the conditions: what the user searches for is never logged.
        (bool IsSet, string Name)[] conditions =
        [
            (!string.IsNullOrWhiteSpace(Criteria.Participants), "participants"),
            (!string.IsNullOrWhiteSpace(Criteria.Subject), "subject"),
            (Criteria.SentFrom is not null, "sent from"),
            (Criteria.SentBefore is not null, "sent before"),
            (Criteria.HasAttachments, "attachments"),
            (Criteria.UnreadOnly, "unread"),
            (Criteria.FlaggedOnly, "flagged"),
        ];
        var used = string.Join('/', conditions.Where(c => c.IsSet).Select(c => c.Name));
        return $"{scope}, {Criteria.Text.Length} characters, conditions: {(used.Length == 0 ? "none" : used)}, skip {Skip}, take {Take}";
    }
}

/// <summary>
/// Handles <see cref="SearchMessagesQuery"/>.
/// </summary>
/// <param name="messages">The message repository.</param>
public sealed class SearchMessagesQueryHandler(IMessageRepository messages)
    : IQueryHandler<SearchMessagesQuery, IReadOnlyList<MailMessage>>
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<MailMessage>> Handle(SearchMessagesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return await messages.SearchAsync(query.Criteria, query.Skip, query.Take, cancellationToken);
    }
}
