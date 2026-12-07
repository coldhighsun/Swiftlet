using Swiftlet.Application.Ai;

namespace Swiftlet.Infrastructure.Tests;

/// <summary>
/// AI settings for tests: one service that every feature uses.
/// </summary>
internal static class AiTestSettings
{
    /// <summary>
    /// The identifier of the service.
    /// </summary>
    public static readonly Guid ProfileId = Guid.NewGuid();

    /// <summary>
    /// Builds settings with one ready Claude service that every feature uses.
    /// </summary>
    /// <returns>The settings.</returns>
    public static AiConfiguration Ready()
    {
        var profile = new AiProfile(
            ProfileId,
            "Test",
            AiProvider.Claude,
            "https://api.anthropic.com",
            AiModels.DefaultClaudeModel,
            AiConfiguration.DefaultMaxInputCharacters,
            "Claude|https://api.anthropic.com");
        return new AiConfiguration([profile], new AiAssignments(ProfileId, ProfileId, ProfileId, ProfileId));
    }

    /// <summary>
    /// Changes the service.
    /// </summary>
    /// <param name="configuration">The settings.</param>
    /// <param name="change">The change.</param>
    /// <returns>The changed settings.</returns>
    public static AiConfiguration WithService(this AiConfiguration configuration, Func<AiProfile, AiProfile> change)
    {
        return configuration with { Profiles = [.. configuration.Profiles.Select(change)] };
    }

    /// <summary>
    /// Takes the service away from a feature.
    /// </summary>
    /// <param name="configuration">The settings.</param>
    /// <param name="feature">The feature.</param>
    /// <returns>The changed settings.</returns>
    public static AiConfiguration Without(this AiConfiguration configuration, AiFeature feature)
    {
        return configuration with { Assignments = configuration.Assignments.With(feature, null) };
    }
}
