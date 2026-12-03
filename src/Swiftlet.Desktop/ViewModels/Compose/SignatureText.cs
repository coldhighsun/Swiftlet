namespace Swiftlet.Desktop.ViewModels.Compose;

/// <summary>
/// Builds the signature block of a message body.
/// </summary>
public static class SignatureText
{
    /// <summary>
    /// The line that separates a signature from the text above it; the trailing space is part of the convention.
    /// </summary>
    public const string Separator = "-- ";

    /// <summary>
    /// Builds the block that is put into a body: the separator line followed by the signature.
    /// </summary>
    /// <param name="signature">The signature of the account; may be <see langword="null"/>.</param>
    /// <returns>The block with <c>\n</c> line ends, or an empty string when there is no signature.</returns>
    public static string Block(string? signature)
    {
        var text = signature?.ReplaceLineEndings("\n").Trim('\n');
        return string.IsNullOrWhiteSpace(text) ? string.Empty : $"{Separator}\n{text}";
    }
}
