using AwesomeAssertions;
using Swiftlet.Application.Accounts;
using Swiftlet.Domain.Accounts;

namespace Swiftlet.Application.Tests;

/// <summary>
/// Tests for <see cref="ProviderPresets"/>.
/// </summary>
public class ProviderPresetsTests
{
    /// <summary>
    /// Verifies known providers resolve, ignoring case and surrounding whitespace.
    /// </summary>
    /// <param name="email">The email address.</param>
    /// <param name="imapHost">The expected IMAP host.</param>
    [Theory]
    [InlineData("me@gmail.com", "imap.gmail.com")]
    [InlineData("Me@GMAIL.COM", "imap.gmail.com")]
    [InlineData("me@outlook.com", "outlook.office365.com")]
    [InlineData("me@hotmail.com", "outlook.office365.com")]
    [InlineData("me@qq.com", "imap.qq.com")]
    [InlineData("me@163.com", "imap.163.com")]
    [InlineData("me@icloud.com", "imap.mail.me.com")]
    public void TryGet_KnownDomain_ReturnsPreset(string email, string imapHost)
    {
        var found = ProviderPresets.TryGet(email, out var preset);

        found.Should().BeTrue();
        preset.Imap.Host.Should().Be(imapHost);
        preset.Imap.UseSsl.Should().BeTrue();
    }

    /// <summary>
    /// Verifies each further provider domain resolves to its servers and flags. Only Zoho and the Microsoft rows are
    /// expected to store sent mail themselves.
    /// </summary>
    /// <param name="domain">The email domain.</param>
    /// <param name="imapHost">The expected IMAP host.</param>
    /// <param name="smtpHost">The expected SMTP host.</param>
    /// <param name="smtpPort">The expected SMTP port; 465 uses implicit TLS and 587 STARTTLS.</param>
    /// <param name="requiresAppPassword">Whether the user is asked for an app password or authorization code.</param>
    [Theory]
    [InlineData("vip.qq.com", "imap.qq.com", "smtp.qq.com", 465, true)]
    [InlineData("yeah.net", "imap.yeah.net", "smtp.yeah.net", 465, true)]
    [InlineData("188.com", "imap.188.com", "smtp.188.com", 465, true)]
    [InlineData("vip.163.com", "imap.vip.163.com", "smtp.vip.163.com", 465, true)]
    [InlineData("vip.126.com", "imap.vip.126.com", "smtp.vip.126.com", 465, true)]
    [InlineData("sina.com", "imap.sina.com", "smtp.sina.com", 465, true)]
    [InlineData("sina.cn", "imap.sina.cn", "smtp.sina.cn", 465, true)]
    [InlineData("vip.sina.com", "imap.vip.sina.com", "smtp.vip.sina.com", 465, true)]
    [InlineData("sohu.com", "imap.sohu.com", "smtp.sohu.com", 465, true)]
    [InlineData("139.com", "imap.139.com", "smtp.139.com", 465, true)]
    [InlineData("189.cn", "imap.189.cn", "smtp.189.cn", 465, true)]
    [InlineData("aliyun.com", "imap.aliyun.com", "smtp.aliyun.com", 465, false)]
    [InlineData("aol.com", "imap.aol.com", "smtp.aol.com", 465, true)]
    [InlineData("zoho.com", "imap.zoho.com", "smtp.zoho.com", 465, false)]
    [InlineData("zohomail.com", "imap.zoho.com", "smtp.zoho.com", 465, false)]
    [InlineData("fastmail.com", "imap.fastmail.com", "smtp.fastmail.com", 465, true)]
    [InlineData("gmx.com", "imap.gmx.com", "mail.gmx.com", 587, false)]
    [InlineData("gmx.us", "imap.gmx.com", "mail.gmx.com", 587, false)]
    [InlineData("gmx.net", "imap.gmx.net", "mail.gmx.net", 587, false)]
    [InlineData("gmx.de", "imap.gmx.net", "mail.gmx.net", 587, false)]
    [InlineData("gmx.at", "imap.gmx.net", "mail.gmx.net", 587, false)]
    [InlineData("gmx.ch", "imap.gmx.net", "mail.gmx.net", 587, false)]
    [InlineData("mail.com", "imap.mail.com", "smtp.mail.com", 587, false)]
    [InlineData("yandex.com", "imap.yandex.com", "smtp.yandex.com", 465, true)]
    [InlineData("yandex.ru", "imap.yandex.com", "smtp.yandex.com", 465, true)]
    [InlineData("ya.ru", "imap.yandex.com", "smtp.yandex.com", 465, true)]
    [InlineData("mail.ru", "imap.mail.ru", "smtp.mail.ru", 465, true)]
    [InlineData("inbox.ru", "imap.mail.ru", "smtp.mail.ru", 465, true)]
    [InlineData("list.ru", "imap.mail.ru", "smtp.mail.ru", 465, true)]
    [InlineData("bk.ru", "imap.mail.ru", "smtp.mail.ru", 465, true)]
    [InlineData("ymail.com", "imap.mail.yahoo.com", "smtp.mail.yahoo.com", 465, true)]
    [InlineData("rocketmail.com", "imap.mail.yahoo.com", "smtp.mail.yahoo.com", 465, true)]
    [InlineData("yahoo.co.uk", "imap.mail.yahoo.com", "smtp.mail.yahoo.com", 465, true)]
    [InlineData("yahoo.fr", "imap.mail.yahoo.com", "smtp.mail.yahoo.com", 465, true)]
    [InlineData("yahoo.de", "imap.mail.yahoo.com", "smtp.mail.yahoo.com", 465, true)]
    [InlineData("yahoo.ca", "imap.mail.yahoo.com", "smtp.mail.yahoo.com", 465, true)]
    [InlineData("yahoo.co.in", "imap.mail.yahoo.com", "smtp.mail.yahoo.com", 465, true)]
    [InlineData("yahoo.com.hk", "imap.mail.yahoo.com", "smtp.mail.yahoo.com", 465, true)]
    [InlineData("yahoo.com.tw", "imap.mail.yahoo.com", "smtp.mail.yahoo.com", 465, true)]
    [InlineData("yahoo.com.sg", "imap.mail.yahoo.com", "smtp.mail.yahoo.com", 465, true)]
    [InlineData("yahoo.com.au", "imap.mail.yahoo.com", "smtp.mail.yahoo.com", 465, true)]
    [InlineData("yahoo.co.jp", "imap.mail.yahoo.co.jp", "smtp.mail.yahoo.co.jp", 465, false)]
    [InlineData("hotmail.co.uk", "outlook.office365.com", "smtp-mail.outlook.com", 587, false)]
    [InlineData("hotmail.fr", "outlook.office365.com", "smtp-mail.outlook.com", 587, false)]
    [InlineData("live.co.uk", "outlook.office365.com", "smtp-mail.outlook.com", 587, false)]
    [InlineData("live.cn", "outlook.office365.com", "smtp-mail.outlook.com", 587, false)]
    [InlineData("hotmail.de", "outlook.office365.com", "smtp-mail.outlook.com", 587, false)]
    [InlineData("hotmail.it", "outlook.office365.com", "smtp-mail.outlook.com", 587, false)]
    [InlineData("hotmail.es", "outlook.office365.com", "smtp-mail.outlook.com", 587, false)]
    [InlineData("live.fr", "outlook.office365.com", "smtp-mail.outlook.com", 587, false)]
    [InlineData("outlook.fr", "outlook.office365.com", "smtp-mail.outlook.com", 587, false)]
    [InlineData("outlook.de", "outlook.office365.com", "smtp-mail.outlook.com", 587, false)]
    [InlineData("outlook.jp", "outlook.office365.com", "smtp-mail.outlook.com", 587, false)]
    [InlineData("yahoo.it", "imap.mail.yahoo.com", "smtp.mail.yahoo.com", 465, true)]
    [InlineData("yahoo.es", "imap.mail.yahoo.com", "smtp.mail.yahoo.com", 465, true)]
    [InlineData("yahoo.com.br", "imap.mail.yahoo.com", "smtp.mail.yahoo.com", 465, true)]
    public void TryGet_FurtherDomain_ReturnsServers(string domain, string imapHost, string smtpHost, int smtpPort, bool requiresAppPassword)
    {
        var found = ProviderPresets.TryGet($"me@{domain}", out var preset);

        found.Should().BeTrue();
        preset.Imap.Should().Be(new ServerEndpoint(imapHost, 993, true));
        preset.Smtp.Should().Be(new ServerEndpoint(smtpHost, smtpPort, smtpPort == 465));
        preset.RequiresAppPassword.Should().Be(requiresAppPassword);
        preset.SavesSentCopyAutomatically.Should().Be(smtpHost is "smtp-mail.outlook.com" or "smtp.zoho.com");
        preset.RequiresMicrosoftSignIn.Should().Be(smtpHost == "smtp-mail.outlook.com");
    }

    /// <summary>
    /// Verifies Outlook.com asks for the Microsoft sign-in instead of an app password.
    /// </summary>
    [Fact]
    public void TryGet_Outlook_RequiresMicrosoftSignIn()
    {
        ProviderPresets.TryGet("a@outlook.com", out var preset);

        preset.RequiresMicrosoftSignIn.Should().BeTrue();
        preset.RequiresAppPassword.Should().BeFalse();
    }

    /// <summary>
    /// Verifies unknown or malformed addresses do not resolve.
    /// </summary>
    /// <param name="email">The email address.</param>
    [Theory]
    [InlineData("me@unknown-company.example")]
    [InlineData("no-at-sign")]
    [InlineData("trailing@")]
    [InlineData("")]
    [InlineData("  ")]
    public void TryGet_UnknownOrInvalid_ReturnsFalse(string email)
    {
        ProviderPresets.TryGet(email, out _).Should().BeFalse();
    }

    /// <summary>
    /// Verifies providers that store Sent copies themselves are flagged, so the client does not duplicate them.
    /// </summary>
    [Fact]
    public void TryGet_GmailAndQq_DifferInSentCopyBehavior()
    {
        ProviderPresets.TryGet("a@gmail.com", out var gmail);
        ProviderPresets.TryGet("a@qq.com", out var qq);

        gmail.SavesSentCopyAutomatically.Should().BeTrue();
        qq.SavesSentCopyAutomatically.Should().BeFalse();
    }

    /// <summary>
    /// Verifies only Microsoft organization accounts get the Microsoft 365 SMTP server.
    /// </summary>
    /// <param name="provider">The provider.</param>
    /// <param name="isOrganizationAccount">Whether the account belongs to an organization.</param>
    /// <param name="smtpHost">The expected SMTP host.</param>
    [Theory]
    [InlineData(OAuthProvider.Microsoft, false, "smtp-mail.outlook.com")]
    [InlineData(OAuthProvider.Microsoft, true, "smtp.office365.com")]
    [InlineData(OAuthProvider.Google, false, "smtp.gmail.com")]
    [InlineData(OAuthProvider.Google, true, "smtp.gmail.com")]
    public void For_ProviderAndAccountType_SelectsSmtpServer(OAuthProvider provider, bool isOrganizationAccount, string smtpHost)
    {
        ProviderPresets.For(provider, isOrganizationAccount).Smtp.Host.Should().Be(smtpHost);
    }

    /// <summary>
    /// Verifies an organization's own domain is recognized by its SMTP server when deciding about Sent copies.
    /// </summary>
    /// <param name="email">The account address.</param>
    /// <param name="smtpHost">The account's SMTP host.</param>
    /// <param name="expected">Whether the provider stores the copy itself.</param>
    [Theory]
    [InlineData("me@contoso.example", "smtp.office365.com", true)]
    [InlineData("me@contoso.example", "SMTP.Office365.com", true)]
    [InlineData("me@contoso.example", "smtp.gmail.com", true)]
    [InlineData("me@contoso.example", "smtp.zoho.com", true)]
    [InlineData("me@gmail.com", "smtp.relay.example", true)]
    [InlineData("me@contoso.example", "smtp.qq.com", false)]
    [InlineData("me@contoso.example", "smtp.contoso.example", false)]
    public void SavesSentCopyAutomatically_Account_ChecksDomainAndSmtpHost(string email, string smtpHost, bool expected)
    {
        var account = MailAccount.Create(
            "Me",
            email,
            AuthMethod.Password,
            new ServerEndpoint("imap.contoso.example", 993, true),
            new ServerEndpoint(smtpHost, 587, false),
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

        ProviderPresets.SavesSentCopyAutomatically(account).Should().Be(expected);
    }
}
