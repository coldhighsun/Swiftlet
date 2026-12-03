namespace Swiftlet.Desktop.ViewModels.Compose;

/// <summary>
/// A request to load content into the rich text editor. Every request is distinct, even one with the same HTML as the
/// request before, so the editor is reset each time the HTML mode is chosen.
/// </summary>
/// <param name="Html">The HTML fragment to edit.</param>
/// <param name="Version">The number of the request, which makes each one different from the one before.</param>
public sealed record HtmlEditorRequest(string Html, int Version);
