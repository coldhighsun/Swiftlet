using Swiftlet.Domain.Accounts;

namespace Swiftlet.Application.Accounts;

/// <summary>
/// Server settings of a well-known mail provider.
/// </summary>
/// <param name="Name">The provider name.</param>
/// <param name="Imap">The IMAP endpoint.</param>
/// <param name="Smtp">The SMTP endpoint.</param>
/// <param name="SavesSentCopyAutomatically">
/// Whether the provider's SMTP server stores a copy in Sent by itself, so the client must not append one.
/// </param>
/// <param name="RequiresAppPassword">Whether the user must create an app password / authorization code.</param>
/// <param name="RequiresMicrosoftSignIn">
/// Whether the provider refuses password sign-in, so the account must be added by signing in with Microsoft.
/// </param>
public sealed record ProviderPreset(
    string Name,
    ServerEndpoint Imap,
    ServerEndpoint Smtp,
    bool SavesSentCopyAutomatically,
    bool RequiresAppPassword,
    bool RequiresMicrosoftSignIn = false);

/// <summary>
/// Looks up server settings by email domain.
/// </summary>
public static class ProviderPresets
{
    /// <summary>
    /// The settings of work and school accounts. Organizations use their own domains, so it is not found by domain.
    /// </summary>
    private static readonly ProviderPreset Microsoft365 = new(
        "Microsoft 365",
        new ServerEndpoint("outlook.office365.com", 993, true),
        new ServerEndpoint("smtp.office365.com", 587, false),
        SavesSentCopyAutomatically: true,
        RequiresAppPassword: false);

    /// <summary>
    /// The known providers keyed by lower-case email domain.
    /// </summary>
    private static readonly Dictionary<string, ProviderPreset> ByDomain = Build();

    /// <summary>
    /// Finds the preset for an email address.
    /// </summary>
    /// <param name="emailAddress">The email address.</param>
    /// <param name="preset">The preset, when found.</param>
    /// <returns><see langword="true"/> if the domain is known.</returns>
    public static bool TryGet(string emailAddress, out ProviderPreset preset)
    {
        preset = default!;
        if (string.IsNullOrWhiteSpace(emailAddress))
        {
            return false;
        }

        var at = emailAddress.LastIndexOf('@');
        if (at < 0 || at == emailAddress.Length - 1)
        {
            return false;
        }

        var domain = emailAddress[(at + 1)..].Trim().ToLowerInvariant();
        return ByDomain.TryGetValue(domain, out preset!);
    }

    /// <summary>
    /// Gets the server settings used for accounts signed in through an OAuth provider.
    /// </summary>
    /// <param name="provider">The OAuth provider.</param>
    /// <param name="isOrganizationAccount">Whether a Microsoft account belongs to an organization.</param>
    /// <returns>The preset of the provider's mail service.</returns>
    public static ProviderPreset For(OAuthProvider provider, bool isOrganizationAccount = false)
    {
        if (provider == OAuthProvider.Microsoft && isOrganizationAccount)
        {
            return Microsoft365;
        }

        var sample = provider == OAuthProvider.Google ? "user@gmail.com" : "user@outlook.com";
        return TryGet(sample, out var preset)
            ? preset
            : throw new InvalidOperationException($"No preset is defined for {provider}.");
    }

    /// <summary>
    /// Tells whether the account's provider stores a copy of sent mail itself. Besides the email domain, the SMTP
    /// server is checked, because an organization's own domain says nothing about its provider.
    /// </summary>
    /// <param name="account">The sending account.</param>
    /// <returns><see langword="true"/> if the client must not append a copy to Sent.</returns>
    public static bool SavesSentCopyAutomatically(MailAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return (TryGet(account.EmailAddress, out var preset) && preset.SavesSentCopyAutomatically)
            || ByDomain.Values.Append(Microsoft365).Any(p => p.SavesSentCopyAutomatically
                && string.Equals(p.Smtp.Host, account.Smtp.Host, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Builds the domain lookup table.
    /// </summary>
    /// <returns>The lookup table.</returns>
    private static Dictionary<string, ProviderPreset> Build()
    {
        var gmail = new ProviderPreset(
            "Gmail",
            new ServerEndpoint("imap.gmail.com", 993, true),
            new ServerEndpoint("smtp.gmail.com", 465, true),
            SavesSentCopyAutomatically: true,
            RequiresAppPassword: true);
        var outlook = new ProviderPreset(
            "Outlook.com",
            new ServerEndpoint("outlook.office365.com", 993, true),
            new ServerEndpoint("smtp-mail.outlook.com", 587, false),
            SavesSentCopyAutomatically: true,
            RequiresAppPassword: false,
            RequiresMicrosoftSignIn: true);
        var qq = new ProviderPreset(
            "QQ Mail",
            new ServerEndpoint("imap.qq.com", 993, true),
            new ServerEndpoint("smtp.qq.com", 465, true),
            SavesSentCopyAutomatically: false,
            RequiresAppPassword: true);
        var netease163 = new ProviderPreset(
            "163 Mail",
            new ServerEndpoint("imap.163.com", 993, true),
            new ServerEndpoint("smtp.163.com", 465, true),
            SavesSentCopyAutomatically: false,
            RequiresAppPassword: true);
        var netease126 = new ProviderPreset(
            "126 Mail",
            new ServerEndpoint("imap.126.com", 993, true),
            new ServerEndpoint("smtp.126.com", 465, true),
            SavesSentCopyAutomatically: false,
            RequiresAppPassword: true);
        var yahoo = new ProviderPreset(
            "Yahoo Mail",
            new ServerEndpoint("imap.mail.yahoo.com", 993, true),
            new ServerEndpoint("smtp.mail.yahoo.com", 465, true),
            SavesSentCopyAutomatically: false,
            RequiresAppPassword: true);
        var icloud = new ProviderPreset(
            "iCloud Mail",
            new ServerEndpoint("imap.mail.me.com", 993, true),
            new ServerEndpoint("smtp.mail.me.com", 587, false),
            SavesSentCopyAutomatically: false,
            RequiresAppPassword: true);
        var gmxCom = new ProviderPreset(
            "GMX",
            new ServerEndpoint("imap.gmx.com", 993, true),
            new ServerEndpoint("mail.gmx.com", 587, false),
            SavesSentCopyAutomatically: false,
            RequiresAppPassword: false);
        var gmxNet = new ProviderPreset(
            "GMX",
            new ServerEndpoint("imap.gmx.net", 993, true),
            new ServerEndpoint("mail.gmx.net", 587, false),
            SavesSentCopyAutomatically: false,
            RequiresAppPassword: false);
        var mailCom = new ProviderPreset(
            "mail.com",
            new ServerEndpoint("imap.mail.com", 993, true),
            new ServerEndpoint("smtp.mail.com", 587, false),
            SavesSentCopyAutomatically: false,
            RequiresAppPassword: false);
        var yahooJapan = new ProviderPreset(
            "Yahoo! JAPAN Mail",
            new ServerEndpoint("imap.mail.yahoo.co.jp", 993, true),
            new ServerEndpoint("smtp.mail.yahoo.co.jp", 465, true),
            SavesSentCopyAutomatically: false,
            RequiresAppPassword: false);
        // Zoho's SMTP server stores sent mail unless the user switches that off in the account settings.
        var zoho = Standard("Zoho Mail", "zoho.com", requiresAppPassword: false) with { SavesSentCopyAutomatically = true };
        var yandex = Standard("Yandex Mail", "yandex.com", requiresAppPassword: true);
        var mailRu = Standard("Mail.ru", "mail.ru", requiresAppPassword: true);

        return new Dictionary<string, ProviderPreset>(StringComparer.Ordinal)
        {
            ["gmail.com"] = gmail,
            ["googlemail.com"] = gmail,
            ["outlook.com"] = outlook,
            ["hotmail.com"] = outlook,
            ["hotmail.co.uk"] = outlook,
            ["hotmail.fr"] = outlook,
            ["hotmail.de"] = outlook,
            ["hotmail.it"] = outlook,
            ["hotmail.es"] = outlook,
            ["live.fr"] = outlook,
            ["outlook.fr"] = outlook,
            ["outlook.de"] = outlook,
            ["outlook.jp"] = outlook,
            ["live.com"] = outlook,
            ["live.co.uk"] = outlook,
            ["live.cn"] = outlook,
            ["msn.com"] = outlook,
            ["qq.com"] = qq,
            ["vip.qq.com"] = qq,
            ["foxmail.com"] = qq,
            ["163.com"] = netease163,
            ["126.com"] = netease126,
            ["yeah.net"] = Standard("Yeah Mail", "yeah.net", requiresAppPassword: true),
            ["188.com"] = Standard("188 Mail", "188.com", requiresAppPassword: true),
            ["vip.163.com"] = Standard("163 VIP Mail", "vip.163.com", requiresAppPassword: true),
            ["vip.126.com"] = Standard("126 VIP Mail", "vip.126.com", requiresAppPassword: true),
            ["sina.com"] = Standard("Sina Mail", "sina.com", requiresAppPassword: true),
            ["sina.cn"] = Standard("Sina Mail", "sina.cn", requiresAppPassword: true),
            ["vip.sina.com"] = Standard("Sina VIP Mail", "vip.sina.com", requiresAppPassword: true),
            ["sohu.com"] = Standard("Sohu Mail", "sohu.com", requiresAppPassword: true),
            ["139.com"] = Standard("139 Mail", "139.com", requiresAppPassword: true),
            ["189.cn"] = Standard("189 Mail", "189.cn", requiresAppPassword: true),
            ["aliyun.com"] = Standard("Aliyun Mail", "aliyun.com", requiresAppPassword: false),
            ["yahoo.com"] = yahoo,
            ["yahoo.co.uk"] = yahoo,
            ["yahoo.fr"] = yahoo,
            ["yahoo.de"] = yahoo,
            ["yahoo.it"] = yahoo,
            ["yahoo.es"] = yahoo,
            ["yahoo.com.br"] = yahoo,
            ["yahoo.ca"] = yahoo,
            ["yahoo.co.in"] = yahoo,
            ["yahoo.com.hk"] = yahoo,
            ["yahoo.com.tw"] = yahoo,
            ["yahoo.com.sg"] = yahoo,
            ["yahoo.com.au"] = yahoo,
            ["ymail.com"] = yahoo,
            ["rocketmail.com"] = yahoo,
            ["yahoo.co.jp"] = yahooJapan,
            ["icloud.com"] = icloud,
            ["me.com"] = icloud,
            ["aol.com"] = Standard("AOL Mail", "aol.com", requiresAppPassword: true),
            ["zoho.com"] = zoho,
            ["zohomail.com"] = zoho,
            ["fastmail.com"] = Standard("Fastmail", "fastmail.com", requiresAppPassword: true),
            ["gmx.com"] = gmxCom,
            ["gmx.us"] = gmxCom,
            ["gmx.net"] = gmxNet,
            ["gmx.de"] = gmxNet,
            ["gmx.at"] = gmxNet,
            ["gmx.ch"] = gmxNet,
            ["mail.com"] = mailCom,
            ["yandex.com"] = yandex,
            ["yandex.ru"] = yandex,
            ["ya.ru"] = yandex,
            ["mail.ru"] = mailRu,
            ["inbox.ru"] = mailRu,
            ["list.ru"] = mailRu,
            ["bk.ru"] = mailRu,
        };
    }

    /// <summary>
    /// Creates the preset of a provider that serves IMAP and SMTP over implicit TLS on <c>imap.</c> and <c>smtp.</c>
    /// hosts of one domain. It is marked as not storing sent mail itself; the caller changes that where it does.
    /// </summary>
    /// <param name="name">The provider name.</param>
    /// <param name="serverDomain">The domain of the server host names.</param>
    /// <param name="requiresAppPassword">Whether the user must create an app password / authorization code.</param>
    /// <returns>The preset.</returns>
    private static ProviderPreset Standard(string name, string serverDomain, bool requiresAppPassword)
    {
        return new ProviderPreset(
            name,
            new ServerEndpoint($"imap.{serverDomain}", 993, true),
            new ServerEndpoint($"smtp.{serverDomain}", 465, true),
            SavesSentCopyAutomatically: false,
            RequiresAppPassword: requiresAppPassword);
    }
}
