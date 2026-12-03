namespace Swiftlet.Domain.Drafts;

/// <summary>
/// Persistence operations for local drafts.
/// </summary>
public interface ILocalDraftRepository
{
    /// <summary>
    /// Adds a draft, or replaces the one with the same identifier.
    /// </summary>
    /// <param name="draft">The draft.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the draft is saved.</returns>
    Task SaveAsync(LocalDraft draft, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a draft with its content.
    /// </summary>
    /// <param name="id">The identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The draft, or <see langword="null"/> if it does not exist.</returns>
    Task<LocalDraft?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the drafts of an account, newest first, without their content.
    /// </summary>
    /// <param name="accountId">The account.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The drafts.</returns>
    Task<IReadOnlyList<LocalDraftSummary>> GetByAccountAsync(Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts the drafts of every account that has some.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The number of drafts per account.</returns>
    Task<IReadOnlyDictionary<Guid, int>> CountByAccountAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a draft. A draft that does not exist is not an error.
    /// </summary>
    /// <param name="id">The identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the draft is gone.</returns>
    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}
