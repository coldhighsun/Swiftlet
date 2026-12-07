using System.Text.Json;
using Swiftlet.Application.Abstractions;

namespace Swiftlet.Application.Ai;

/// <summary>
/// Keeps one API key per saved service in the secret store, bound to the destination it was entered for, so a key is
/// never sent to another host.
/// </summary>
/// <param name="secrets">The secret store.</param>
public sealed class AiKeyStore(ISecretStore secrets)
{
    /// <summary>
    /// The stored value.
    /// </summary>
    /// <param name="Destination">The destination the key belongs to.</param>
    /// <param name="Key">The API key.</param>
    private sealed record StoredKey(string Destination, string Key);

    /// <summary>
    /// Gets the name of the secret holding the key of a service.
    /// </summary>
    /// <param name="profileId">The service.</param>
    /// <returns>The name.</returns>
    public static string SecretName(Guid profileId)
    {
        return $"ai:apikey:profile:{profileId:N}";
    }

    /// <summary>
    /// Gets the name earlier versions stored a key under, one per kind of service. Only the service taken over from
    /// them (<see cref="AiProfile.MigratedId"/>) still reads it.
    /// </summary>
    /// <param name="provider">The provider.</param>
    /// <returns>The name.</returns>
    public static string LegacySecretName(AiProvider provider)
    {
        return $"ai:apikey:{provider}";
    }

    /// <summary>
    /// Gets the key of a service for a destination.
    /// </summary>
    /// <param name="profileId">The service.</param>
    /// <param name="provider">The kind of service.</param>
    /// <param name="endpoint">The address about to be used.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The key, or <see langword="null"/> when none is stored for that destination.</returns>
    public async Task<string?> GetAsync(
        Guid profileId,
        AiProvider provider,
        Uri endpoint,
        CancellationToken cancellationToken = default)
    {
        var text = await secrets.GetAsync(SecretName(profileId), cancellationToken);
        if (text is null && profileId == AiProfile.MigratedId)
        {
            text = await secrets.GetAsync(LegacySecretName(provider), cancellationToken);
        }

        if (text is null)
        {
            return null;
        }

        try
        {
            var stored = JsonSerializer.Deserialize<StoredKey>(text);
            return stored?.Destination == AiEndpoint.Destination(provider, endpoint) ? stored.Key : null;
        }
        catch (JsonException)
        {
            // A damaged entry only means the key has to be typed again.
            return null;
        }
    }

    /// <summary>
    /// Stores the key of a service, replacing its previous one.
    /// </summary>
    /// <param name="profileId">The service.</param>
    /// <param name="provider">The kind of service.</param>
    /// <param name="endpoint">The address the key belongs to.</param>
    /// <param name="key">The API key.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the key is stored.</returns>
    public Task SetAsync(
        Guid profileId,
        AiProvider provider,
        Uri endpoint,
        string key,
        CancellationToken cancellationToken = default)
    {
        var stored = new StoredKey(AiEndpoint.Destination(provider, endpoint), key);
        return secrets.SetAsync(SecretName(profileId), JsonSerializer.Serialize(stored), cancellationToken);
    }

    /// <summary>
    /// Reads the stored entry of a service as it is, to put it back with <see cref="RestoreEntryAsync"/>.
    /// </summary>
    /// <param name="profileId">The service.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The entry, or <see langword="null"/> when there is none.</returns>
    public Task<string?> ReadEntryAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        return secrets.GetAsync(SecretName(profileId), cancellationToken);
    }

    /// <summary>
    /// Puts an entry back as it was before it was replaced.
    /// </summary>
    /// <param name="profileId">The service.</param>
    /// <param name="entry">The previous entry, or <see langword="null"/> when there was none.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the entry is as before.</returns>
    public Task RestoreEntryAsync(Guid profileId, string? entry, CancellationToken cancellationToken = default)
    {
        return entry is null
            ? secrets.RemoveAsync(SecretName(profileId), cancellationToken)
            : secrets.SetAsync(SecretName(profileId), entry, cancellationToken);
    }

    /// <summary>
    /// Removes the key of a service.
    /// </summary>
    /// <param name="profileId">The service.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the key is removed.</returns>
    public async Task RemoveAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        await secrets.RemoveAsync(SecretName(profileId), cancellationToken);
        if (profileId != AiProfile.MigratedId)
        {
            return;
        }

        foreach (var provider in Enum.GetValues<AiProvider>())
        {
            await secrets.RemoveAsync(LegacySecretName(provider), cancellationToken);
        }
    }
}
