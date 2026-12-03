using System.Text.Json;

namespace Swiftlet.Desktop.ViewModels.Compose;

/// <summary>
/// What the rich text editor of the compose window holds.
/// </summary>
/// <param name="Html">The formatted body as an HTML fragment.</param>
/// <param name="Text">The same body as plain text.</param>
public sealed record HtmlEditorContent(string Html, string Text)
{
    /// <summary>
    /// Reads the answer of the editor page to a script that returns its content. The web view hands a string result back as
    /// a JSON string, which itself holds a JSON object, so both layers are removed; a plain JSON object is accepted too.
    /// </summary>
    /// <param name="raw">The raw script result.</param>
    /// <returns>The content, or <see langword="null"/> when the answer is not what the page sends.</returns>
    public static HtmlEditorContent? Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            using var outer = JsonDocument.Parse(raw);
            if (outer.RootElement.ValueKind == JsonValueKind.String)
            {
                using var inner = JsonDocument.Parse(outer.RootElement.GetString()!);
                return FromObject(inner.RootElement);
            }

            return FromObject(outer.RootElement);
        }
        catch (JsonException)
        {
            // The page answered with something else (for example "null" while it is loading): there is no content to read.
            return null;
        }
    }

    /// <summary>
    /// Reads the content from the JSON object the editor page builds.
    /// </summary>
    /// <param name="element">The JSON object.</param>
    /// <returns>The content, or <see langword="null"/> when a part is missing.</returns>
    private static HtmlEditorContent? FromObject(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty("html", out var html) && html.ValueKind == JsonValueKind.String
            && element.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
        {
            return new HtmlEditorContent(html.GetString()!, text.GetString()!);
        }

        return null;
    }
}
