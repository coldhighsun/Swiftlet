using Mediator;
using Microsoft.Extensions.AI;
using Swiftlet.Application.Logging;

namespace Swiftlet.Application.Ai;

/// <summary>
/// Switches AI on for a service, or saves a changed service while AI is on. The service is asked for a tiny answer
/// first, and nothing is saved unless it answers: AI counts as enabled only after a successful test. Switching on
/// records the destination as confirmed, so the caller must have asked the user first when that destination is new.
/// </summary>
/// <param name="Provider">The kind of service.</param>
/// <param name="Endpoint">The base address.</param>
/// <param name="Model">The model identifier.</param>
/// <param name="MaxInputCharacters">The largest amount of message text sent with one request.</param>
/// <param name="ApiKey">A newly typed API key, or <see langword="null"/> to use and keep the stored one.</param>
public sealed record EnableAiCommand(
    AiProvider Provider,
    string Endpoint,
    string Model,
    int MaxInputCharacters,
    string? ApiKey) : ICommand<Unit>, ILogDetails
{
    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        var host = AiEndpoint.TryParse(Endpoint, out var endpoint) ? endpoint.Host : "invalid";
        return $"provider {Provider}, host {host}, model {Model}, new key {ApiKey is not null}";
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
/// Handles <see cref="EnableAiCommand"/>; it fails with <see cref="AiException"/> when the service does not answer, and
/// then changes nothing.
/// </summary>
/// <param name="settings">The settings store.</param>
/// <param name="keys">The API key store.</param>
/// <param name="clients">The client factory.</param>
public sealed class EnableAiCommandHandler(IAiSettings settings, AiKeyStore keys, IAiClientFactory clients)
    : ICommandHandler<EnableAiCommand, Unit>
{
    /// <inheritdoc />
    public async ValueTask<Unit> Handle(EnableAiCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!AiEndpoint.TryParse(command.Endpoint, out var endpoint))
        {
            throw new ArgumentException("The address is not acceptable.", nameof(command));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(command.Model);
        var apiKey = command.ApiKey?.Trim();
        await AiConnectionProbe.RunAsync(
            clients, keys, command.Provider, endpoint, command.Model.Trim(), apiKey, cancellationToken);

        // The service answered: only now is anything stored. A caller that gave up meanwhile (for example one that
        // switched AI off) must not see AI switched on afterwards.
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.IsNullOrEmpty(apiKey))
        {
            await keys.SetAsync(command.Provider, endpoint, apiKey, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();

        settings.SetAi(settings.Ai with
        {
            IsEnabled = true,
            Provider = command.Provider,
            Endpoint = command.Endpoint.Trim(),
            Model = command.Model.Trim(),
            MaxInputCharacters = Math.Clamp(
                command.MaxInputCharacters, AiConfiguration.MinInputCharacters, AiConfiguration.MaxAllowedInputCharacters),
            ConfirmedDestination = AiEndpoint.Destination(command.Provider, endpoint),
        });
        return Unit.Value;
    }
}

/// <summary>
/// Switches AI off. The service settings, the stored key and the agreed destination stay, so switching on again for the
/// same service needs only a successful test.
/// </summary>
public sealed record DisableAiCommand : ICommand<Unit>;

/// <summary>
/// Handles <see cref="DisableAiCommand"/>.
/// </summary>
/// <param name="settings">The settings store.</param>
public sealed class DisableAiCommandHandler(IAiSettings settings) : ICommandHandler<DisableAiCommand, Unit>
{
    /// <inheritdoc />
    public ValueTask<Unit> Handle(DisableAiCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        settings.SetAi(settings.Ai with { IsEnabled = false });
        return ValueTask.FromResult(Unit.Value);
    }
}

/// <summary>
/// Saves the two switches of the automatic classification and leaves everything else as it was. It never switches AI on:
/// that happens only through <see cref="EnableAiCommand"/>.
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
        settings.SetAi(settings.Ai with
        {
            AutoClassifyNewMail = command.AutoClassifyNewMail,
            AutoCreateLabels = command.AutoCreateLabels,
        });
        return ValueTask.FromResult(Unit.Value);
    }
}

/// <summary>
/// Removes the stored API key of a provider.
/// </summary>
/// <param name="Provider">The provider.</param>
public sealed record RemoveAiKeyCommand(AiProvider Provider) : ICommand<Unit>, ILogDetails
{
    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        return $"provider {Provider}";
    }
}

/// <summary>
/// Handles <see cref="RemoveAiKeyCommand"/>.
/// </summary>
/// <param name="keys">The API key store.</param>
public sealed class RemoveAiKeyCommandHandler(AiKeyStore keys) : ICommandHandler<RemoveAiKeyCommand, Unit>
{
    /// <inheritdoc />
    public async ValueTask<Unit> Handle(RemoveAiKeyCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await keys.RemoveAsync(command.Provider, cancellationToken);
        return Unit.Value;
    }
}

/// <summary>
/// Sends a tiny request holding no mail content to check that a service answers.
/// </summary>
/// <param name="Provider">The kind of service.</param>
/// <param name="Endpoint">The base address.</param>
/// <param name="Model">The model identifier.</param>
/// <param name="ApiKey">A newly typed API key, or <see langword="null"/> to use the stored one.</param>
public sealed record TestAiConnectionCommand(AiProvider Provider, string Endpoint, string Model, string? ApiKey)
    : ICommand<Unit>, ILogDetails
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
            clients, keys, command.Provider, endpoint, command.Model.Trim(), command.ApiKey?.Trim(), cancellationToken);
        return Unit.Value;
    }
}

/// <summary>
/// Asks whether an API key is stored for a destination.
/// </summary>
/// <param name="Provider">The kind of service.</param>
/// <param name="Endpoint">The base address.</param>
public sealed record HasAiKeyQuery(AiProvider Provider, string Endpoint) : IQuery<bool>;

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
            && await keys.GetAsync(query.Provider, endpoint, cancellationToken) is not null;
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
    /// <param name="provider">The kind of service.</param>
    /// <param name="endpoint">The base address.</param>
    /// <param name="model">The model identifier.</param>
    /// <param name="apiKey">The typed key, or <see langword="null"/> or empty to use the stored one.</param>
    /// <param name="cancellationToken">A token that cancels the request.</param>
    /// <returns>A task that completes when the service answered; it fails with <see cref="AiException"/> otherwise.</returns>
    public static async Task RunAsync(
        IAiClientFactory clients,
        AiKeyStore keys,
        AiProvider provider,
        Uri endpoint,
        string model,
        string? apiKey,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(apiKey))
        {
            apiKey = await keys.GetAsync(provider, endpoint, cancellationToken);
        }

        using var client = clients.Create(new AiConnection(provider, endpoint, model, apiKey));
        await client.GetResponseAsync(
            "Reply with the single word OK.",
            new ChatOptions { MaxOutputTokens = TestOutputTokens },
            cancellationToken);
    }
}
