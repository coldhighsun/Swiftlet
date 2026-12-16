using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;

namespace Swiftlet.Infrastructure.Mail;

/// <summary>
/// Creates the MailKit clients with the settings every connection shares.
/// </summary>
internal static class MailClients
{
    /// <summary>
    /// The network timeout for IMAP and SMTP operations.
    /// </summary>
    public static readonly TimeSpan NetworkTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Creates an IMAP client.
    /// </summary>
    /// <returns>A new client; the caller disposes it.</returns>
    public static ImapClient CreateImapClient()
    {
        return new ImapClient
        {
            Timeout = (int)NetworkTimeout.TotalMilliseconds,
            ServerCertificateValidationCallback = ValidateServerCertificate,
        };
    }

    /// <summary>
    /// Creates an SMTP client.
    /// </summary>
    /// <returns>A new client; the caller disposes it.</returns>
    public static SmtpClient CreateSmtpClient()
    {
        return new SmtpClient
        {
            Timeout = (int)NetworkTimeout.TotalMilliseconds,
            ServerCertificateValidationCallback = ValidateServerCertificate,
        };
    }

    /// <summary>
    /// Gets a value indicating whether a missing revocation answer is tolerated on this platform.
    /// </summary>
    /// <remarks>
    /// Only macOS: its certificate validation never downloads a CRL, so a certificate that publishes only one
    /// (Gmail) always reports an unknown revocation status. Elsewhere a failed lookup still refuses the connection.
    /// </remarks>
    internal static bool ToleratesMissingRevocationAnswer { get; } = OperatingSystem.IsMacOS();

    /// <summary>
    /// Decides whether a server certificate is acceptable.
    /// </summary>
    /// <param name="errors">The policy errors found by the platform.</param>
    /// <param name="chainStatus">The status entries of the certificate chain.</param>
    /// <param name="tolerateMissingRevocationAnswer">Whether a chain whose only problem is a missing revocation answer is accepted.</param>
    /// <returns><see langword="true"/> when there is no error, or when the only problem is that no revocation answer could be obtained and that is tolerated.</returns>
    internal static bool AcceptsCertificate(SslPolicyErrors errors, IReadOnlyCollection<X509ChainStatus> chainStatus, bool tolerateMissingRevocationAnswer)
    {
        ArgumentNullException.ThrowIfNull(chainStatus);
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        // Anything but chain errors (a missing certificate, a host name mismatch) is refused. A missing revocation
        // answer is not a revoked certificate; the chain itself, its dates and its trust anchor are still validated,
        // and any other status, including Revoked, still refuses the connection.
        if (!tolerateMissingRevocationAnswer || errors != SslPolicyErrors.RemoteCertificateChainErrors || chainStatus.Count == 0)
        {
            return false;
        }

        return chainStatus.All(static s => s.Status is X509ChainStatusFlags.RevocationStatusUnknown or X509ChainStatusFlags.OfflineRevocation);
    }

    /// <summary>
    /// The callback MailKit calls with the platform's validation result.
    /// </summary>
    /// <param name="sender">The client.</param>
    /// <param name="certificate">The server certificate.</param>
    /// <param name="chain">The certificate chain.</param>
    /// <param name="errors">The policy errors found by the platform.</param>
    /// <returns><see langword="true"/> to continue the connection.</returns>
    private static bool ValidateServerCertificate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        return AcceptsCertificate(errors, chain?.ChainStatus ?? [], ToleratesMissingRevocationAnswer);
    }
}
