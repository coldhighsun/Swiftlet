using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Swiftlet.Application.Abstractions;
using Swiftlet.Application.Ai;
using Swiftlet.Application.Logging;
using Swiftlet.Application.Sync;
using Swiftlet.Domain.Accounts;
using Swiftlet.Domain.Contacts;
using Swiftlet.Domain.Folders;
using Swiftlet.Domain.Drafts;
using Swiftlet.Domain.Labels;
using Swiftlet.Domain.Messages;
using Swiftlet.Infrastructure.Ai;
using Swiftlet.Infrastructure.Mail;
using Swiftlet.Infrastructure.OAuth;
using Swiftlet.Infrastructure.Persistence;
using Swiftlet.Infrastructure.Persistence.Encryption;
using Swiftlet.Infrastructure.Persistence.Repositories;
using Swiftlet.Infrastructure.Security;
using Swiftlet.Infrastructure.Sync;

namespace Swiftlet.Infrastructure;

/// <summary>
/// Dependency injection registration for the infrastructure layer.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers persistence, secret storage, OAuth 2.0, MailKit IMAP/SMTP services and the background workers.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="dataDirectory">The directory holding the global SQLite database, the per-account mail databases (accounts subdirectory), settings and file-based secrets.</param>
    /// <returns>The same service collection.</returns>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string dataDirectory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);

        Directory.CreateDirectory(dataDirectory);
        var databasePath = Path.Combine(dataDirectory, "swiftlet.db");
        var oauthSettingsPath = Path.Combine(dataDirectory, "oauth.json");

        services.AddSingleton(sp =>
        {
            // The file-based fallback store keeps its key beside the data, so encrypting with it would protect nothing.
            var store = sp.GetRequiredService<ISecretStore>();
            return new DatabaseProtection(
                dataDirectory, store, store is not DataProtectionSecretStore, logger: sp.GetService<ILogger<DatabaseProtection>>());
        });
        services.AddSingleton<IDatabaseProtection>(sp => sp.GetRequiredService<DatabaseProtection>());
        services.AddSingleton<IDatabaseConnectionStrings>(sp => sp.GetRequiredService<DatabaseProtection>());
        services.AddDbContext<GlobalDbContext>((sp, options) =>
            options.UseSqlite(sp.GetRequiredService<IDatabaseConnectionStrings>().GetConnectionString(databasePath)));
        services.AddSingleton<IAccountDbContextFactory>(sp => new AccountDbContextFactory(
            Path.Combine(dataDirectory, "accounts"),
            sp.GetService<ILogger<AccountDbContextFactory>>(),
            sp.GetRequiredService<IDatabaseConnectionStrings>(),
            sp.GetService<LogNames>()));
        services.AddScoped<AccountContextProvider>();
        services.AddScoped<IAccountRepository, AccountRepository>();
        services.AddScoped<IFolderRepository, FolderRepository>();
        services.AddScoped<IMessageRepository, MessageRepository>();
        services.AddScoped<IAiResultStore, AiResultStore>();
        services.AddScoped<ILabelRepository, LabelRepository>();
        services.AddScoped<IContactRepository, ContactRepository>();
        services.AddScoped<ILocalDraftRepository, LocalDraftRepository>();
        services.AddSingleton<IRemoteImageRules, RemoteImageRuleStore>();

        services.AddSingleton<ISecretStore>(sp => PlatformSecretStore.Create(dataDirectory, sp.GetRequiredService<ILoggerFactory>().CreateLogger("Swiftlet.Secrets")));

        services.AddSingleton(_ => OAuthClientConfiguration.Load(oauthSettingsPath, Environment.GetEnvironmentVariable));
        services.AddSingleton(_ => new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) })
        {
            Timeout = TimeSpan.FromSeconds(30),
        });
        services.AddSingleton<OAuthTokenClient>();
        services.AddSingleton<IBrowserLauncher, ProcessBrowserLauncher>();
        services.AddSingleton<IAccessTokenProvider, OAuthTokenService>();
        services.AddSingleton<IOAuthAuthorizer>(sp => new OAuthAuthorizer(
            sp.GetRequiredService<OAuthTokenClient>(),
            sp.GetRequiredService<IBrowserLauncher>(),
            sp.GetRequiredService<OAuthClientConfiguration>(),
            oauthSettingsPath));

        services.AddSingleton<MailKitImapSessionFactory>();
        services.AddSingleton(sp => new PooledImapSessionFactory(
            sp.GetRequiredService<MailKitImapSessionFactory>(),
            sp.GetRequiredService<AccountConnectionRevisions>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<PooledImapSessionFactory>>()));
        services.AddSingleton<IImapSessionFactory>(sp => sp.GetRequiredService<PooledImapSessionFactory>());
        services.AddHostedService<ImapSessionPoolShutdown>();
        services.AddSingleton<IMailSender, MailKitMailSender>();
        services.AddSingleton<IAttachmentPreviewer, AttachmentPreviewer>();
        services.AddSingleton<IAiClientFactory, AiClientFactory>();
        services.AddHostedService<AccountSyncWorker>();
        services.AddHostedService<InboxWatcher>();
        services.AddHostedService<BackfillWorker>();
        services.AddHostedService<DeletionWorker>();
        services.AddHostedService<TrashCleanupWorker>();
        services.AddHostedService<FlagPushWorker>();
        services.AddHostedService<AutoClassifyWorker>();
        services.AddSingleton<AccountDatabaseMaintenance>();
        services.AddHostedService<DatabaseMaintenanceWorker>();
        return services;
    }
}
