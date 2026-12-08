using Mediator;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Swiftlet.Application.Logging;

namespace Swiftlet.Application.Ai;

/// <summary>
/// Adds a service, or saves a changed one. The service is asked for a tiny answer first, and nothing is saved unless it
/// answers. Saving records the destination as confirmed, so the caller must have asked the user first when that
/// destination is new. Assignments are not changed.
/// </summary>
/// <param name="Id">The service; an unknown identifier adds one.</param>
/// <param name="Name">The name, which no other service may have.</param>
/// <param name="Provider">The kind of service.</param>
/// <param name="Endpoint">The base address.</param>
/// <param name="Model">The model identifier.</param>
/// <param name="MaxInputCharacters">The largest amount of message text sent with one request.</param>
/// <param name="ApiKey">A newly typed API key, or <see langword="null"/> to use and keep the stored one.</param>
/// <param name="TranslationSegment">How large the parts of a long message are when translating.</param>
public sealed record SaveAiProfileCommand(
    Guid Id,
    string Name,
    AiProvider Provider,
    string Endpoint,
    string Model,
    int MaxInputCharacters,
    string? ApiKey,
    AiTranslationSegment TranslationSegment = AiTranslationSegment.Standard) : ICommand<Unit>, ILogDetails
{
    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        var host = AiEndpoint.TryParse(Endpoint, out var endpoint) ? endpoint.Host : "invalid";
        return $"provider {Provider}, host {host}, model {Model}, segment {TranslationSegment}, new key {ApiKey is not null}";
    }

    /// <summary>
    /// Describes the request without the API key.
    /// </summary>
    /// <returns>The description.</returns>
    public override string ToString()
    {
        return DescribeForLog(new LogNames());
    }
}

/// <summary>
/// Handles <see cref="SaveAiProfileCommand"/>; it fails with <see cref="AiException"/> when the service does not answer,
/// and then changes nothing.
/// </summary>
/// <param name="settings">The settings store.</param>
/// <param name="keys">The API key store.</param>
/// <param name="clients">The client factory.</param>
/// <param name="logger">The logger.</param>
public sealed class SaveAiProfileCommandHandler(
    IAiSettings settings,
    AiKeyStore keys,
    IAiClientFactory clients,
    ILogger<SaveAiProfileCommandHandler>? logger = null)
    : ICommandHandler<SaveAiProfileCommand, Unit>
{
    /// <inheritdoc />
    public async ValueTask<Unit> Handle(SaveAiProfileCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!AiEndpoint.TryParse(command.Endpoint, out var endpoint))
        {
            throw new ArgumentException("The address is not acceptable.", nameof(command));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(command.Model);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.Name);
        var name = command.Name.Trim();
        if (name.Length > AiProfile.MaxNameLength
            || settings.Ai.Profiles.Any(
                p => p.Id != command.Id && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("The name is too long or already used.", nameof(command));
        }

        var apiKey = command.ApiKey?.Trim();
        await AiConnectionProbe.RunAsync(
            clients, keys, command.Id, command.Provider, endpoint, command.Model.Trim(), apiKey, cancellationToken);

        // The service answered: only now is anything stored. A caller that gave up meanwhile must not see the service
        // saved afterwards.
        cancellationToken.ThrowIfCancellationRequested();
        var profile = new AiProfile(
            command.Id,
            name,
            command.Provider,
            command.Endpoint.Trim(),
            command.Model.Trim(),
            Math.Clamp(
                command.MaxInputCharacters, AiConfiguration.MinInputCharacters, AiConfiguration.MaxAllowedInputCharacters),
            AiEndpoint.Destination(command.Provider, endpoint),
            command.TranslationSegment);
        if (string.IsNullOrEmpty(apiKey))
        {
            Store(profile);
            return Unit.Value;
        }

        var previousKey = await keys.ReadEntryAsync(command.Id, cancellationToken);
        await keys.SetAsync(command.Id, command.Provider, endpoint, apiKey, cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Store(profile);
        }
        catch
        {
            // The new key belongs to a service that was not saved: without this the previous service would lose its
            // key, or a key would stay behind for a service that does not exist. The failure itself goes on.
            if (!settings.Ai.Profiles.Contains(profile))
            {
                await RestoreKeyAsync(command.Id, previousKey);
            }

            throw;
        }

        return Unit.Value;
    }

    /// <summary>
    /// Adds the service to the settings, or replaces the one with its identifier.
    /// </summary>
    /// <param name="profile">The service.</param>
    private void Store(AiProfile profile)
    {
        var current = settings.Ai;
        List<AiProfile> profiles = [.. current.Profiles];
        var index = profiles.FindIndex(p => p.Id == profile.Id);
        if (index < 0)
        {
            profiles.Add(profile);
        }
        else
        {
            profiles[index] = profile;
        }

        settings.SetAi(current with { Profiles = profiles });
    }

    /// <summary>
    /// Puts the key entry back as it was. A failure is only logged, so that the reason of the failed save is the one
    /// that reaches the user.
    /// </summary>
    /// <param name="id">The service.</param>
    /// <param name="entry">The previous entry, or <see langword="null"/> when there was none.</param>
    /// <returns>A task that completes when the entry was restored or the attempt failed.</returns>
    private async Task RestoreKeyAsync(Guid id, string? entry)
    {
        try
        {
            // Not cancellable: it undoes a change after the caller already gave up.
            await keys.RestoreEntryAsync(id, entry, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "The previous API key of an AI service could not be restored");
        }
    }
}

/// <summary>
/// Removes a service with its key; the features that used it have none afterwards.
/// </summary>
/// <param name="Id">The service.</param>
public sealed record DeleteAiProfileCommand(Guid Id) : ICommand<Unit>;

/// <summary>
/// Handles <see cref="DeleteAiProfileCommand"/>.
/// </summary>
/// <param name="settings">The settings store.</param>
/// <param name="keys">The API key store.</param>
public sealed class DeleteAiProfileCommandHandler(IAiSettings settings, AiKeyStore keys)
    : ICommandHandler<DeleteAiProfileCommand, Unit>
{
    /// <inheritdoc />
    public async ValueTask<Unit> Handle(DeleteAiProfileCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // The key first: when it cannot be removed the service stays listed, so the user can delete it again.
        await keys.RemoveAsync(command.Id, cancellationToken);

        var current = settings.Ai;
        var assignments = current.Assignments;
        foreach (var feature in Enum.GetValues<AiFeature>())
        {
            if (assignments.For(feature) == command.Id)
            {
                assignments = assignments.With(feature, null);
            }
        }

        settings.SetAi(current with
        {
            Profiles = [.. current.Profiles.Where(p => p.Id != command.Id)],
            Assignments = assignments,
            // Without a service the automatic classification is switched off, so that choosing a service later does
            // not start sending new mail without the user asking for it again.
            AutoClassifyNewMail = current.AutoClassifyNewMail && assignments.Classification is not null,
        });

        return Unit.Value;
    }
}

/// <summary>
/// Chooses the service of a feature, or takes it away.
/// </summary>
/// <param name="Feature">The feature.</param>
/// <param name="ProfileId">The service, or <see langword="null"/> to switch the feature off.</param>
public sealed record AssignAiFeatureCommand(AiFeature Feature, Guid? ProfileId) : ICommand<Unit>, ILogDetails
{
    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        return $"feature {Feature}, assigned {ProfileId is not null}";
    }
}

/// <summary>
/// Handles <see cref="AssignAiFeatureCommand"/>.
/// </summary>
/// <param name="settings">The settings store.</param>
public sealed class AssignAiFeatureCommandHandler(IAiSettings settings) : ICommandHandler<AssignAiFeatureCommand, Unit>
{
    /// <inheritdoc />
    public ValueTask<Unit> Handle(AssignAiFeatureCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var current = settings.Ai;
        if (command.ProfileId is { } id && !current.Profiles.Any(p => p.Id == id && p.IsReady))
        {
            throw new InvalidOperationException($"AI service {id} cannot be used.");
        }

        var assignments = current.Assignments.With(command.Feature, command.ProfileId);
        settings.SetAi(current with
        {
            Assignments = assignments,
            // See DeleteAiProfileCommandHandler: taking the service away also switches the automatic classification off.
            AutoClassifyNewMail = current.AutoClassifyNewMail && assignments.Classification is not null,
        });
        return ValueTask.FromResult(Unit.Value);
    }
}

/// <summary>
/// Saves the two switches of the automatic classification and leaves everything else as it was. It gives no feature a
/// service: that happens only through <see cref="AssignAiFeatureCommand"/>.
/// </summary>
/// <param name="AutoClassifyNewMail">Whether new mail is classified and labelled automatically.</param>
/// <param name="AutoCreateLabels">Whether the automatic classification may create labels.</param>
public sealed record SetAiOptionsCommand(bool AutoClassifyNewMail, bool AutoCreateLabels)
    : ICommand<Unit>, ILogDetails
{
    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        return $"auto classify {AutoClassifyNewMail}, auto create labels {AutoCreateLabels}";
    }
}

/// <summary>
/// Handles <see cref="SetAiOptionsCommand"/>.
/// </summary>
/// <param name="settings">The settings store.</param>
public sealed class SetAiOptionsCommandHandler(IAiSettings settings) : ICommandHandler<SetAiOptionsCommand, Unit>
{
    /// <inheritdoc />
    public ValueTask<Unit> Handle(SetAiOptionsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var current = settings.Ai;
        settings.SetAi(current with
        {
            // Never on without a service for classifying, whatever the page showed when the choice was made.
            AutoClassifyNewMail = command.AutoClassifyNewMail && current.Assignments.Classification is not null,
            AutoCreateLabels = command.AutoCreateLabels,
        });
        return ValueTask.FromResult(Unit.Value);
    }
}

/// <summary>
/// Sends a tiny request holding no mail content to check that a service answers.
/// </summary>
/// <param name="ProfileId">The service whose stored key is used when none is typed.</param>
/// <param name="Provider">The kind of service.</param>
/// <param name="Endpoint">The base address.</param>
/// <param name="Model">The model identifier.</param>
/// <param name="ApiKey">A newly typed API key, or <see langword="null"/> to use the stored one.</param>
public sealed record TestAiConnectionCommand(
    Guid ProfileId,
    AiProvider Provider,
    string Endpoint,
    string Model,
    string? ApiKey) : ICommand<Unit>, ILogDetails
{
    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        var host = AiEndpoint.TryParse(Endpoint, out var endpoint) ? endpoint.Host : "invalid";
        return $"provider {Provider}, host {host}, model {Model}";
    }

    /// <summary>
    /// Describes the request without the API key.
    /// </summary>
    /// <returns>The description.</returns>
    public override string ToString()
    {
        return DescribeForLog(new LogNames());
    }
}

/// <summary>
/// Handles <see cref="TestAiConnectionCommand"/>; it fails with <see cref="AiException"/> when the service does not
/// answer.
/// </summary>
/// <param name="clients">The client factory.</param>
/// <param name="keys">The API key store.</param>
public sealed class TestAiConnectionCommandHandler(IAiClientFactory clients, AiKeyStore keys)
    : ICommandHandler<TestAiConnectionCommand, Unit>
{
    /// <inheritdoc />
    public async ValueTask<Unit> Handle(TestAiConnectionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!AiEndpoint.TryParse(command.Endpoint, out var endpoint))
        {
            throw new ArgumentException("The address is not acceptable.", nameof(command));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(command.Model);
        await AiConnectionProbe.RunAsync(
            clients,
            keys,
            command.ProfileId,
            command.Provider,
            endpoint,
            command.Model.Trim(),
            command.ApiKey?.Trim(),
            cancellationToken);
        return Unit.Value;
    }
}

/// <summary>
/// Asks whether an API key is stored for a service and destination.
/// </summary>
/// <param name="ProfileId">The service.</param>
/// <param name="Provider">The kind of service.</param>
/// <param name="Endpoint">The base address.</param>
public sealed record HasAiKeyQuery(Guid ProfileId, AiProvider Provider, string Endpoint) : IQuery<bool>;

/// <summary>
/// Handles <see cref="HasAiKeyQuery"/>.
/// </summary>
/// <param name="keys">The API key store.</param>
public sealed class HasAiKeyQueryHandler(AiKeyStore keys) : IQueryHandler<HasAiKeyQuery, bool>
{
    /// <inheritdoc />
    public async ValueTask<bool> Handle(HasAiKeyQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return AiEndpoint.TryParse(query.Endpoint, out var endpoint)
            && await keys.GetAsync(query.ProfileId, query.Provider, endpoint, cancellationToken) is not null;
    }
}

/// <summary>
/// Sends the tiny test request that decides whether a service is usable.
/// </summary>
internal static class AiConnectionProbe
{
    /// <summary>
    /// The output limit of the test request; models that think before answering count that too, so it is not tiny.
    /// </summary>
    private const int TestOutputTokens = 1_024;

    /// <summary>
    /// Asks the service for a tiny answer that holds no mail content.
    /// </summary>
    /// <param name="clients">The client factory.</param>
    /// <param name="keys">The API key store, used when no key was typed.</param>
    /// <param name="profileId">The service whose stored key is used.</param>
    /// <param name="provider">The kind of service.</param>
    /// <param name="endpoint">The base address.</param>
    /// <param name="model">The model identifier.</param>
    /// <param name="apiKey">The typed key, or <see langword="null"/> or empty to use the stored one.</param>
    /// <param name="cancellationToken">A token that cancels the request.</param>
    /// <returns>A task that completes when the service answered; it fails with <see cref="AiException"/> otherwise.</returns>
    public static async Task RunAsync(
        IAiClientFactory clients,
        AiKeyStore keys,
        Guid profileId,
        AiProvider provider,
        Uri endpoint,
        string model,
        string? apiKey,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(apiKey))
        {
            apiKey = await keys.GetAsync(profileId, provider, endpoint, cancellationToken);
        }

        using var client = clients.Create(new AiConnection(provider, endpoint, model, apiKey));
        await client.GetResponseAsync(
            "Reply with the single word OK.",
            new ChatOptions { MaxOutputTokens = TestOutputTokens },
            cancellationToken);
    }
}
