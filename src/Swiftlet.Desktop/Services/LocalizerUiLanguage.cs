using Swiftlet.Application.Ai;
using Swiftlet.Desktop.Localization;

namespace Swiftlet.Desktop.Services;

/// <summary>
/// Gives background work the language of the interface as the localizer currently has it.
/// </summary>
/// <param name="localizer">The localizer.</param>
public sealed class LocalizerUiLanguage(ILocalizer localizer) : IUiLanguage
{
    /// <inheritdoc />
    public string CultureName => localizer.Language;
}
