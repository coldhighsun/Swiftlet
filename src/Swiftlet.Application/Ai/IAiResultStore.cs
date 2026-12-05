namespace Swiftlet.Application.Ai;

/// <summary>
/// Keeps the complete answers about messages in the account's database, so asking about the same message again costs
/// nothing, also after a restart. An answer is replaced only when the user asks for a fresh one.
/// </summary>
public interface IAiResultStore
{
    /// <summary>
    /// Gets a stored answer.
    /// </summary>
    /// <param name="accountId">The account that owns the message.</param>
    /// <param name="messageId">The message.</param>
    /// <param name="task">The task.</param>
    /// <param name="language">The language of the answer.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The answer, or <see langword="null"/> when there is none.</returns>
    Task<AiResult?> GetAsync(
        Guid accountId,
        Guid messageId,
        AiMessageTask task,
        AiLanguage language,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores an answer, replacing an earlier one for the same message, task and language.
    /// </summary>
    /// <param name="accountId">The account that owns the message.</param>
    /// <param name="messageId">The message.</param>
    /// <param name="task">The task.</param>
    /// <param name="language">The language of the answer.</param>
    /// <param name="result">The answer.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the answer is stored.</returns>
    Task SaveAsync(
        Guid accountId,
        Guid messageId,
        AiMessageTask task,
        AiLanguage language,
        AiResult result,
        CancellationToken cancellationToken = default);
}
