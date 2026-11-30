using AwesomeAssertions;
using Swiftlet.Application.Ai;
using Swiftlet.Desktop.Services;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests <see cref="LocalizerUiLanguage"/>.
/// </summary>
public sealed class LocalizerUiLanguageTests
{
    /// <summary>
    /// Background work sees the language the interface is in.
    /// </summary>
    [Fact]
    public void CultureName_ChineseInterface_MapsToSimplifiedChinese()
    {
        var language = new LocalizerUiLanguage(TestLocalizer.Chinese());

        AiLanguages.FromCultureName(language.CultureName).Should().Be(AiLanguage.SimplifiedChinese);
    }

    /// <summary>
    /// An English interface gives English.
    /// </summary>
    [Fact]
    public void CultureName_EnglishInterface_MapsToEnglish()
    {
        var language = new LocalizerUiLanguage(TestLocalizer.English());

        AiLanguages.FromCultureName(language.CultureName).Should().Be(AiLanguage.English);
    }
}
