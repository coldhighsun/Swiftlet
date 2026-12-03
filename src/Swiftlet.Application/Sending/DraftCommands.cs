using Mediator;
using Swiftlet.Application.Abstractions;
using Swiftlet.Application.Logging;
using Swiftlet.Domain.Accounts;
using Swiftlet.Domain.Drafts;

namespace Swiftlet.Application.Sending;

/// <summary>
/// Saves a message being written as a draft: in the Drafts folder of the account's server, or in the local store when
/// the server has none. The version saved before is replaced.
/// </summary>
/// <param name="AccountId">The account the message is written from.</param>
/// <param name="Message">The message as written so far; it may lack recipients.</param>
/// <param name="Previous">The draft saved before, or <see langword="null"/>.</param>
public sealed record SaveDraftCommand(Guid AccountId, OutgoingMessage Message, DraftReference? Previous)
    : ICommand<DraftReference?>, IAccountRequest, ILogDetails
{
    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        return $"attachments={Message.Attachments.Count} replaces={Previous is not null}";
    }
}

/// <summary>
/// Handles <see cref="SaveDraftCommand"/>.
/// </summary>
/// <param name="accounts">The account repository.</param>
/// <param name="sender">The mail sender, which also stores drafts on the server.</param>
/// <param name="localDrafts">The local draft store.</param>
public sealed class SaveDraftCommandHandler(IAccountRepository accounts, IMailSender sender, ILocalDraftRepository localDrafts)
    : ICommandHandler<SaveDraftCommand, DraftReference?>
{
    /// <inheritdoc />
    public async ValueTask<DraftReference?> Handle(SaveDraftCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var account = await accounts.GetAsync(command.AccountId, cancellationToken)
            ?? throw new InvalidOperationException($"Account {command.AccountId} was not found.");

        // A draft that already lives locally stays there, so it is not split between the two places.
        if (command.Previous?.LocalId is null)
        {
            var saved = await sender.SaveDraftAsync(account, command.Message, command.Previous, cancellationToken);
            if (saved is not null)
            {
                return saved;
            }
        }

        var id = command.Previous?.LocalId ?? Guid.NewGuid();
        var recipients = string.Join(", ", command.Message.To.Concat(command.Message.Cc).Concat(command.Message.Bcc));
        await localDrafts.SaveAsync(
            LocalDraft.Create(
                id,
                account.Id,
                command.Message.Subject,
                recipients,
                DateTimeOffset.UtcNow,
                LocalDraftSerializer.Serialize(command.Message),
                PreviewOf(command.Message.TextBody),
                command.Message.Attachments.Count > 0),
            cancellationToken);
        return DraftReference.ForLocal(id);
    }

    /// <summary>
    /// Takes the start of the text for the list: line breaks and runs of spaces become single spaces.
    /// </summary>
    /// <param name="text">The text of the message.</param>
    /// <returns>At most 120 characters.</returns>
    public static string PreviewOf(string text)
    {
        const int Length = 120;
        var builder = new System.Text.StringBuilder(Length);
        var pendingSpace = false;
        foreach (var character in text ?? string.Empty)
        {
            if (char.IsWhiteSpace(character))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(character);
            if (builder.Length >= Length)
            {
                break;
            }
        }

        return builder.ToString();
    }
}

/// <summary>
/// Deletes a draft saved earlier, for example after the message was sent or the user discarded it.
/// </summary>
/// <param name="AccountId">The account the draft belongs to.</param>
/// <param name="Draft">The draft to delete.</param>
public sealed record DiscardDraftCommand(Guid AccountId, DraftReference Draft) : ICommand<Unit>, IAccountRequest;

/// <summary>
/// Handles <see cref="DiscardDraftCommand"/>.
/// </summary>
/// <param name="accounts">The account repository.</param>
/// <param name="sender">The mail sender, which also stores drafts on the server.</param>
/// <param name="localDrafts">The local draft store.</param>
public sealed class DiscardDraftCommandHandler(IAccountRepository accounts, IMailSender sender, ILocalDraftRepository localDrafts)
    : ICommandHandler<DiscardDraftCommand, Unit>
{
    /// <inheritdoc />
    public async ValueTask<Unit> Handle(DiscardDraftCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Draft.LocalId is { } id)
        {
            await localDrafts.DeleteAsync(id, cancellationToken);
            return Unit.Value;
        }

        var account = await accounts.GetAsync(command.AccountId, cancellationToken)
            ?? throw new InvalidOperationException($"Account {command.AccountId} was not found.");
        await sender.DiscardDraftAsync(account, command.Draft, cancellationToken);
        return Unit.Value;
    }
}

/// <summary>
/// Lists the local drafts of an account, newest first.
/// </summary>
/// <param name="AccountId">The account.</param>
public sealed record GetLocalDraftsQuery(Guid AccountId) : IQuery<IReadOnlyList<LocalDraftSummary>>, IAccountRequest;

/// <summary>
/// Handles <see cref="GetLocalDraftsQuery"/>.
/// </summary>
/// <param name="localDrafts">The local draft store.</param>
public sealed class GetLocalDraftsQueryHandler(ILocalDraftRepository localDrafts)
    : IQueryHandler<GetLocalDraftsQuery, IReadOnlyList<LocalDraftSummary>>
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<LocalDraftSummary>> Handle(GetLocalDraftsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return await localDrafts.GetByAccountAsync(query.AccountId, cancellationToken);
    }
}

/// <summary>
/// Counts the local drafts per account.
/// </summary>
public sealed record GetLocalDraftCountsQuery : IQuery<IReadOnlyDictionary<Guid, int>>;

/// <summary>
/// Handles <see cref="GetLocalDraftCountsQuery"/>.
/// </summary>
/// <param name="localDrafts">The local draft store.</param>
public sealed class GetLocalDraftCountsQueryHandler(ILocalDraftRepository localDrafts)
    : IQueryHandler<GetLocalDraftCountsQuery, IReadOnlyDictionary<Guid, int>>
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<Guid, int>> Handle(GetLocalDraftCountsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return await localDrafts.CountByAccountAsync(cancellationToken);
    }
}

/// <summary>
/// A local draft with its content, ready to be opened for editing.
/// </summary>
/// <param name="Id">The identifier of the draft.</param>
/// <param name="AccountId">The account the message is written from.</param>
/// <param name="Message">The message.</param>
public sealed record LocalDraftContent(Guid Id, Guid AccountId, OutgoingMessage Message);

/// <summary>
/// Gets a local draft with its content.
/// </summary>
/// <param name="Id">The identifier of the draft.</param>
public sealed record GetLocalDraftQuery(Guid Id) : IQuery<LocalDraftContent?>;

/// <summary>
/// Handles <see cref="GetLocalDraftQuery"/>.
/// </summary>
/// <param name="localDrafts">The local draft store.</param>
public sealed class GetLocalDraftQueryHandler(ILocalDraftRepository localDrafts)
    : IQueryHandler<GetLocalDraftQuery, LocalDraftContent?>
{
    /// <inheritdoc />
    public async ValueTask<LocalDraftContent?> Handle(GetLocalDraftQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var draft = await localDrafts.GetAsync(query.Id, cancellationToken);
        return draft is null
            ? null
            : new LocalDraftContent(draft.Id, draft.AccountId, LocalDraftSerializer.Deserialize(draft.Content));
    }
}
