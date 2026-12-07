using Swiftlet.Application.Ai;

namespace Swiftlet.Desktop.ViewModels.Settings;

/// <summary>
/// One saved service in the list of the AI page.
/// </summary>
/// <param name="profile">The service.</param>
public sealed class AiProfileItemViewModel(AiProfile profile)
{
    /// <summary>
    /// Gets the identifier.
    /// </summary>
    public Guid Id { get; } = profile.Id;

    /// <summary>
    /// Gets the name.
    /// </summary>
    public string Name { get; } = profile.Name;

    /// <summary>
    /// Gets the host and model.
    /// </summary>
    public string Summary { get; } = AiEndpoint.TryParse(profile.Endpoint, out var endpoint)
        ? $"{endpoint.Authority} · {profile.Model}"
        : $"{profile.Endpoint} · {profile.Model}";
}
