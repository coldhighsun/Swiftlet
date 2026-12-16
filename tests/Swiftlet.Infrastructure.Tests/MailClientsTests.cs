using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using AwesomeAssertions;
using Swiftlet.Infrastructure.Mail;

namespace Swiftlet.Infrastructure.Tests;

/// <summary>
/// Tests for <see cref="MailClients"/>.
/// </summary>
public sealed class MailClientsTests
{
    /// <summary>
    /// Creates a chain status entry.
    /// </summary>
    /// <param name="flags">The status flag.</param>
    /// <returns>The entry.</returns>
    private static X509ChainStatus Status(X509ChainStatusFlags flags)
    {
        return new X509ChainStatus { Status = flags, StatusInformation = flags.ToString() };
    }

    /// <summary>
    /// The clients keep the revocation check on and install the tolerant validation callback.
    /// </summary>
    [Fact]
    public void CreateImapClient_Default_ChecksRevocationWithTolerantCallback()
    {
        using var client = MailClients.CreateImapClient();

        client.CheckCertificateRevocation.Should().BeTrue();
        client.ServerCertificateValidationCallback.Should().NotBeNull();
        client.Timeout.Should().Be((int)MailClients.NetworkTimeout.TotalMilliseconds);
    }

    /// <summary>
    /// The SMTP client follows the same rule as the IMAP client.
    /// </summary>
    [Fact]
    public void CreateSmtpClient_Default_ChecksRevocationWithTolerantCallback()
    {
        using var client = MailClients.CreateSmtpClient();

        client.CheckCertificateRevocation.Should().BeTrue();
        client.ServerCertificateValidationCallback.Should().NotBeNull();
        client.Timeout.Should().Be((int)MailClients.NetworkTimeout.TotalMilliseconds);
    }

    /// <summary>
    /// A fully valid certificate is accepted.
    /// </summary>
    [Fact]
    public void AcceptsCertificate_NoErrors_ReturnsTrue()
    {
        MailClients.AcceptsCertificate(SslPolicyErrors.None, [], false).Should().BeTrue();
    }

    /// <summary>
    /// Gmail on macOS: only a CRL exists, .NET cannot fetch it and reports the revocation status as unknown.
    /// </summary>
    [Theory]
    [InlineData(X509ChainStatusFlags.RevocationStatusUnknown)]
    [InlineData(X509ChainStatusFlags.OfflineRevocation)]
    public void AcceptsCertificate_OnlyRevocationUnknown_ReturnsTrue(X509ChainStatusFlags flag)
    {
        var result = MailClients.AcceptsCertificate(SslPolicyErrors.RemoteCertificateChainErrors, [Status(flag)], true);

        result.Should().BeTrue();
    }

    /// <summary>
    /// Both "unknown" kinds together are still only a missing answer.
    /// </summary>
    [Fact]
    public void AcceptsCertificate_BothUnknownKinds_ReturnsTrue()
    {
        var result = MailClients.AcceptsCertificate(
            SslPolicyErrors.RemoteCertificateChainErrors,
            [Status(X509ChainStatusFlags.RevocationStatusUnknown), Status(X509ChainStatusFlags.OfflineRevocation)],
            true);

        result.Should().BeTrue();
    }

    /// <summary>
    /// A certificate the CA has revoked is refused.
    /// </summary>
    [Fact]
    public void AcceptsCertificate_Revoked_ReturnsFalse()
    {
        var result = MailClients.AcceptsCertificate(
            SslPolicyErrors.RemoteCertificateChainErrors,
            [Status(X509ChainStatusFlags.Revoked)],
            true);

        result.Should().BeFalse();
    }

    /// <summary>
    /// An unknown revocation status next to a real chain problem does not make the certificate acceptable.
    /// </summary>
    [Theory]
    [InlineData(X509ChainStatusFlags.Revoked)]
    [InlineData(X509ChainStatusFlags.UntrustedRoot)]
    [InlineData(X509ChainStatusFlags.NotTimeValid)]
    [InlineData(X509ChainStatusFlags.PartialChain)]
    public void AcceptsCertificate_UnknownPlusRealProblem_ReturnsFalse(X509ChainStatusFlags problem)
    {
        var result = MailClients.AcceptsCertificate(
            SslPolicyErrors.RemoteCertificateChainErrors,
            [Status(X509ChainStatusFlags.RevocationStatusUnknown), Status(problem)],
            true);

        result.Should().BeFalse();
    }

    /// <summary>
    /// A host name mismatch is refused even when the chain only lacks a revocation answer.
    /// </summary>
    [Fact]
    public void AcceptsCertificate_NameMismatchWithUnknownRevocation_ReturnsFalse()
    {
        var result = MailClients.AcceptsCertificate(
            SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch,
            [Status(X509ChainStatusFlags.RevocationStatusUnknown)],
            true);

        result.Should().BeFalse();
    }

    /// <summary>
    /// A missing certificate is refused.
    /// </summary>
    [Fact]
    public void AcceptsCertificate_CertificateNotAvailable_ReturnsFalse()
    {
        var result = MailClients.AcceptsCertificate(SslPolicyErrors.RemoteCertificateNotAvailable, [], true);

        result.Should().BeFalse();
    }

    /// <summary>
    /// A chain error that comes without any status entry cannot be explained, so it is refused.
    /// </summary>
    [Fact]
    public void AcceptsCertificate_ChainErrorWithoutStatus_ReturnsFalse()
    {
        var result = MailClients.AcceptsCertificate(SslPolicyErrors.RemoteCertificateChainErrors, [], true);

        result.Should().BeFalse();
    }

    /// <summary>
    /// Where revocation lookups work (not macOS), a missing revocation answer still refuses the connection.
    /// </summary>
    [Theory]
    [InlineData(X509ChainStatusFlags.RevocationStatusUnknown)]
    [InlineData(X509ChainStatusFlags.OfflineRevocation)]
    public void AcceptsCertificate_RevocationUnknownWithoutTolerance_ReturnsFalse(X509ChainStatusFlags flag)
    {
        var result = MailClients.AcceptsCertificate(SslPolicyErrors.RemoteCertificateChainErrors, [Status(flag)], false);

        result.Should().BeFalse();
    }

    /// <summary>
    /// The tolerance is only switched on for macOS.
    /// </summary>
    [Fact]
    public void ToleratesMissingRevocationAnswer_CurrentPlatform_OnlyOnMacOS()
    {
        MailClients.ToleratesMissingRevocationAnswer.Should().Be(OperatingSystem.IsMacOS());
    }

    /// <summary>
    /// The delegate handed to MailKit refuses a missing certificate and copes with a missing chain.
    /// </summary>
    [Fact]
    public void ServerCertificateValidationCallback_NoCertificateAndNoChain_ReturnsFalse()
    {
        using var client = MailClients.CreateImapClient();

        var result = client.ServerCertificateValidationCallback!(this, null, null, SslPolicyErrors.RemoteCertificateNotAvailable);

        result.Should().BeFalse();
    }

    /// <summary>
    /// The delegate accepts a certificate without any error, also when the chain is not given.
    /// </summary>
    [Fact]
    public void ServerCertificateValidationCallback_NoErrorsAndNoChain_ReturnsTrue()
    {
        using var client = MailClients.CreateSmtpClient();

        var result = client.ServerCertificateValidationCallback!(this, null, null, SslPolicyErrors.None);

        result.Should().BeTrue();
    }

    /// <summary>
    /// A chain error with no chain to explain it is refused.
    /// </summary>
    [Fact]
    public void ServerCertificateValidationCallback_ChainErrorAndNoChain_ReturnsFalse()
    {
        using var client = MailClients.CreateImapClient();

        var result = client.ServerCertificateValidationCallback!(this, null, null, SslPolicyErrors.RemoteCertificateChainErrors);

        result.Should().BeFalse();
    }
}
