namespace Swiftlet.Application.Ai;

/// <summary>
/// Tells background work which language the user's interface is in, so text it asks an AI service for, such as new label
/// names, matches the interface.
/// </summary>
public interface IUiLanguage
{
    /// <summary>
    /// Gets the code of the effective interface language, for example <c>en</c>, <c>zh-Hans</c> or <c>zh-Hant</c>.
    /// </summary>
    string CultureName { get; }
}

/// <summary>
/// The interface language used when the application does not provide one: English.
/// </summary>
public sealed class DefaultUiLanguage : IUiLanguage
{
    /// <inheritdoc />
    public string CultureName => "en";
}
