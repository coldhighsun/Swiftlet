namespace Swiftlet.Infrastructure.Mail;

/// <summary>
/// The limits of the IMAP connection pool.
/// </summary>
internal sealed record ImapPoolOptions
{
    /// <summary>
    /// Gets how many unused connections are kept per account; the same as the connections one sync uses.
    /// </summary>
    public int MaxIdlePerAccount { get; init; } = 3;

    /// <summary>
    /// Gets how long an unused connection is kept; longer than the default sync interval of five minutes, so a timed sync reuses it.
    /// </summary>
    public TimeSpan IdleLifetime { get; init; } = TimeSpan.FromMinutes(7);

    /// <summary>
    /// Gets how long a connection is reused at most, which bounds how long a session outlives the sign-in it was opened with.
    /// </summary>
    public TimeSpan MaxLifetime { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Gets how long the server may take to answer before an unused connection counts as dead.
    /// </summary>
    public TimeSpan HealthCheckTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets how often expired connections are closed.
    /// </summary>
    public TimeSpan SweepInterval { get; init; } = TimeSpan.FromMinutes(1);
}
