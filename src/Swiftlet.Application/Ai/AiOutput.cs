namespace Swiftlet.Application.Ai;

/// <summary>
/// The language an AI answer is written in.
/// </summary>
public enum AiLanguage
{
    /// <summary>
    /// English.
    /// </summary>
    English,

    /// <summary>
    /// Simplified Chinese.
    /// </summary>
    SimplifiedChinese,

    /// <summary>
    /// Traditional Chinese.
    /// </summary>
    TraditionalChinese,
}

/// <summary>
/// Maps interface languages to <see cref="AiLanguage"/>.
/// </summary>
public static class AiLanguages
{
    /// <summary>
    /// Gets the answer language that matches an interface language.
    /// </summary>
    /// <param name="code">The culture name of the interface, for example <c>zh-Hans</c>.</param>
    /// <returns>Traditional or Simplified Chinese for a Chinese culture, otherwise English.</returns>
    public static AiLanguage FromCultureName(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (code.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase))
        {
            return AiLanguage.TraditionalChinese;
        }

        return code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
            ? AiLanguage.SimplifiedChinese
            : AiLanguage.English;
    }
}

/// <summary>
/// What a part of a streamed AI answer says.
/// </summary>
public enum AiOutputKind
{
    /// <summary>
    /// The next piece of the answer.
    /// </summary>
    Text,

    /// <summary>
    /// Only the beginning of the message was sent, because it is longer than the input limit.
    /// </summary>
    InputTruncated,

    /// <summary>
    /// The answer stopped at the output limit.
    /// </summary>
    OutputTruncated,

    /// <summary>
    /// The model declined; any text received before is to be discarded.
    /// </summary>
    Refused,

    /// <summary>
    /// The translated message as HTML, whole; it replaces an earlier one.
    /// </summary>
    Html,

    /// <summary>
    /// How far a translation of a message by pieces has come.
    /// </summary>
    Progress,

    /// <summary>
    /// Some pieces of the message stayed in their language, because the model gave no usable translation of them.
    /// </summary>
    PartlyTranslated,
}

/// <summary>
/// A part of a streamed AI answer.
/// </summary>
/// <param name="Kind">What the part says.</param>
/// <param name="Text">The text of a <see cref="AiOutputKind.Text"/> part, or the HTML of a <see cref="AiOutputKind.Html"/> part.</param>
/// <param name="Done">How many pieces are done (<see cref="AiOutputKind.Progress"/>), or how many stayed untranslated (<see cref="AiOutputKind.PartlyTranslated"/>).</param>
/// <param name="Total">How many pieces there are (<see cref="AiOutputKind.Progress"/>).</param>
public sealed record AiOutput(AiOutputKind Kind, string Text = "", int Done = 0, int Total = 0);
