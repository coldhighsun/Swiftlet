using System.Collections.Concurrent;

namespace Swiftlet.Application.Sync;

/// <summary>
/// Counts the changes that make the connections of an account outdated (IMAP server or password, a new sign-in, removal),
/// so that whoever holds a connection or waits out a failure notices that it works with outdated settings.
/// </summary>
/// <remarks>
/// Read the revision before reading the account: a change in between then only causes one needless reconnect.
/// </remarks>
public sealed class AccountConnectionRevisions
{
    /// <summary>
    /// The number of changes per account since the application started.
    /// </summary>
    private readonly ConcurrentDictionary<Guid, int> _revisions = new();

    /// <summary>
    /// Raised after a revision changed, on the thread that changed it.
    /// </summary>
    public event EventHandler<AccountConnectionChangedEventArgs>? Changed;

    /// <summary>
    /// Gets the current revision of an account.
    /// </summary>
    /// <param name="accountId">The account identifier.</param>
    /// <returns>The revision; zero until the settings change.</returns>
    public int Get(Guid accountId)
    {
        return _revisions.GetValueOrDefault(accountId);
    }

    /// <summary>
    /// Records that the connections of an account are outdated; call it after the change is stored.
    /// </summary>
    /// <param name="accountId">The account identifier.</param>
    public void Bump(Guid accountId)
    {
        _revisions.AddOrUpdate(accountId, 1, static (_, revision) => revision + 1);
        Changed?.Invoke(this, new AccountConnectionChangedEventArgs(accountId));
    }
}
