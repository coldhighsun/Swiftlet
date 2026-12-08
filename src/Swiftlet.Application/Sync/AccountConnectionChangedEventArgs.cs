namespace Swiftlet.Application.Sync;

/// <summary>
/// Names the account whose connections are outdated.
/// </summary>
/// <param name="accountId">The account identifier.</param>
public sealed class AccountConnectionChangedEventArgs(Guid accountId) : EventArgs
{
    /// <summary>
    /// Gets the account identifier.
    /// </summary>
    public Guid AccountId { get; } = accountId;
}
