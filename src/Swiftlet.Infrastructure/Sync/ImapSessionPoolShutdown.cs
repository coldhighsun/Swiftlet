using Microsoft.Extensions.Hosting;
using Swiftlet.Infrastructure.Mail;

namespace Swiftlet.Infrastructure.Sync;

/// <summary>
/// Signs out the unused pooled IMAP connections when the application stops.
/// </summary>
/// <param name="pool">The connection pool.</param>
internal sealed class ImapSessionPoolShutdown(PooledImapSessionFactory pool) : IHostedService
{
    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await pool.CloseAsync().WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Out of time; the process ends and the server drops the connections itself.
        }
    }
}
