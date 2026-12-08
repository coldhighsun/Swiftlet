using System.Text.Json.Serialization;

namespace Swiftlet.Application.Ai;

/// <summary>
/// The kind of service that answers AI requests.
/// </summary>
public enum AiProvider
{
    /// <summary>
    /// The Claude Messages API.
    /// </summary>
    Claude,

    /// <summary>
    /// Any service speaking the OpenAI chat completions protocol, local ones included.
    /// </summary>
    OpenAiCompatible,
}

/// <summary>
/// An AI feature that can be given one of the saved services.
/// </summary>
public enum AiFeature
{
    /// <summary>
    /// Summarizing a message.
    /// </summary>
    Summary,

    /// <summary>
    /// Translating a message.
    /// </summary>
    Translation,

    /// <summary>
    /// Helping to write: rewriting the user's text and drafting a reply.
    /// </summary>
    Writing,

    /// <summary>
    /// Suggesting labels for messages, on request and for new mail.
    /// </summary>
    Classification,
}

/// <summary>
/// How much of a long message one request of a translation carries. The input limit of the service still applies.
/// </summary>
public enum AiTranslationSegment
{
    /// <summary>
    /// The default.
    /// </summary>
    Standard,

    /// <summary>
    /// Small parts, for small local models.
    /// </summary>
    Small,

    /// <summary>
    /// Large parts: fewer requests and more context, for capable models.
    /// </summary>
    Large,
}

/// <summary>
/// One saved AI service. The API key is not part of it; it lives in the secret store.
/// </summary>
/// <param name="Id">The identifier, which assignments and the stored key refer to.</param>
/// <param name="Name">The name the user gave it.</param>
/// <param name="Provider">The kind of service.</param>
/// <param name="Endpoint">The base address of the service.</param>
/// <param name="Model">The model identifier.</param>
/// <param name="MaxInputCharacters">The largest amount of message text sent with one request.</param>
/// <param name="ConfirmedDestination">The destination the user agreed to send mail content to, see <see cref="AiEndpoint.Destination"/>.</param>
/// <param name="TranslationSegment">How large the parts of a long message are when translating.</param>
public sealed record AiProfile(
    Guid Id,
    string Name,
    AiProvider Provider,
    string Endpoint,
    string Model,
    int MaxInputCharacters,
    string? ConfirmedDestination,
    AiTranslationSegment TranslationSegment = AiTranslationSegment.Standard)
{
    /// <summary>
    /// The longest name a service can have.
    /// </summary>
    public const int MaxNameLength = 50;

    /// <summary>
    /// The identifier of the service taken over from the single service of earlier versions; its key may still be
    /// stored under the old name.
    /// </summary>
    public static readonly Guid MigratedId = new("5b0c6c1e-9d0a-4f6e-9a57-3a2f1c7d8e40");

    /// <summary>
    /// Gets a value indicating whether mail content may be sent: complete, and addressed to the destination the user
    /// agreed to. A settings file edited to point elsewhere is therefore not ready.
    /// </summary>
    [JsonIgnore]
    public bool IsReady =>
        !string.IsNullOrWhiteSpace(Model)
        && AiEndpoint.TryParse(Endpoint, out var endpoint)
        && ConfirmedDestination == AiEndpoint.Destination(Provider, endpoint);
}

/// <summary>
/// Which service each feature uses; a feature without one is not available.
/// </summary>
/// <param name="Summary">The service of <see cref="AiFeature.Summary"/>.</param>
/// <param name="Translation">The service of <see cref="AiFeature.Translation"/>.</param>
/// <param name="Writing">The service of <see cref="AiFeature.Writing"/>.</param>
/// <param name="Classification">The service of <see cref="AiFeature.Classification"/>.</param>
public sealed record AiAssignments(
    Guid? Summary = null,
    Guid? Translation = null,
    Guid? Writing = null,
    Guid? Classification = null)
{
    /// <summary>
    /// Gets the service of a feature.
    /// </summary>
    /// <param name="feature">The feature.</param>
    /// <returns>The identifier of the service, or <see langword="null"/>.</returns>
    public Guid? For(AiFeature feature)
    {
        return feature switch
        {
            AiFeature.Summary => Summary,
            AiFeature.Translation => Translation,
            AiFeature.Writing => Writing,
            AiFeature.Classification => Classification,
            _ => throw new ArgumentOutOfRangeException(nameof(feature), feature, null),
        };
    }

    /// <summary>
    /// Gives a feature another service.
    /// </summary>
    /// <param name="feature">The feature.</param>
    /// <param name="profileId">The service, or <see langword="null"/> for none.</param>
    /// <returns>The changed assignments.</returns>
    public AiAssignments With(AiFeature feature, Guid? profileId)
    {
        return feature switch
        {
            AiFeature.Summary => this with { Summary = profileId },
            AiFeature.Translation => this with { Translation = profileId },
            AiFeature.Writing => this with { Writing = profileId },
            AiFeature.Classification => this with { Classification = profileId },
            _ => throw new ArgumentOutOfRangeException(nameof(feature), feature, null),
        };
    }
}

/// <summary>
/// The saved AI settings: the services and what each is used for.
/// </summary>
/// <param name="Profiles">The saved services, in the order they were added.</param>
/// <param name="Assignments">Which service each feature uses.</param>
/// <param name="AutoClassifyNewMail">
/// Whether every new message is classified and the result applied without asking. Off by default, because it sends mail
/// content to the service without a request for each message.
/// </param>
/// <param name="AutoCreateLabels">Whether the automatic classification may create labels that do not exist yet.</param>
public sealed record AiConfiguration(
    IReadOnlyList<AiProfile> Profiles,
    AiAssignments Assignments,
    bool AutoClassifyNewMail = false,
    bool AutoCreateLabels = true)
{
    /// <summary>
    /// The default input limit.
    /// </summary>
    public const int DefaultMaxInputCharacters = 12_000;

    /// <summary>
    /// The smallest input limit that can be chosen.
    /// </summary>
    public const int MinInputCharacters = 1_000;

    /// <summary>
    /// The largest input limit that can be chosen.
    /// </summary>
    public const int MaxAllowedInputCharacters = 500_000;

    /// <summary>
    /// Gets the settings of a new installation: no service, so every feature is off.
    /// </summary>
    public static AiConfiguration Default { get; } = new([], new AiAssignments());

    /// <summary>
    /// Gets a value indicating whether new mail is classified automatically: classification has a service and the user
    /// switched the automatic classification on.
    /// </summary>
    [JsonIgnore]
    public bool IsAutoClassifyActive => AutoClassifyNewMail && IsAvailable(AiFeature.Classification);

    /// <summary>
    /// Gets the service a feature uses.
    /// </summary>
    /// <param name="feature">The feature.</param>
    /// <returns>The service, or <see langword="null"/> when the feature has none that is ready.</returns>
    public AiProfile? ProfileFor(AiFeature feature)
    {
        return Assignments.For(feature) is { } id
            ? Profiles.FirstOrDefault(p => p.Id == id && p.IsReady)
            : null;
    }

    /// <summary>
    /// Gets a value indicating whether a feature can be used.
    /// </summary>
    /// <param name="feature">The feature.</param>
    /// <returns><see langword="true"/> when the feature has a service that is ready.</returns>
    public bool IsAvailable(AiFeature feature)
    {
        return ProfileFor(feature) is not null;
    }
}

/// <summary>
/// The models offered in the settings; any other identifier can be typed.
/// </summary>
public static class AiModels
{
    /// <summary>
    /// The Claude model selected by default.
    /// </summary>
    public const string DefaultClaudeModel = "claude-opus-5-5";

    /// <summary>
    /// Gets the suggested Claude models.
    /// </summary>
    public static IReadOnlyList<string> Claude { get; } =
        [DefaultClaudeModel, "claude-sonnet-5-5", "claude-haiku-5-5"];
}
