using System.Text.Json;
using System.Text.Json.Serialization;
using Swiftlet.Application.Ai;

namespace Swiftlet.Desktop.Settings;

/// <summary>
/// Reads the translation segment size of an AI service. Anything unknown (an edited file, or a size of a later version)
/// becomes the standard size, so that it does not cost the user the whole service.
/// </summary>
internal sealed class TranslationSegmentConverter : JsonConverter<AiTranslationSegment>
{
    /// <inheritdoc />
    public override bool HandleNull => true;

    /// <inheritdoc />
    public override AiTranslationSegment Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String
            && Enum.TryParse<AiTranslationSegment>(reader.GetString(), ignoreCase: true, out var named)
            && Enum.IsDefined(named))
        {
            return named;
        }

        if (reader.TokenType == JsonTokenType.Number
            && reader.TryGetInt32(out var number)
            && Enum.IsDefined((AiTranslationSegment)number))
        {
            return (AiTranslationSegment)number;
        }

        reader.Skip();
        return AiTranslationSegment.Standard;
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, AiTranslationSegment value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToString());
    }
}
