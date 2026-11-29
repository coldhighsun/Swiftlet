using AwesomeAssertions;
using Swiftlet.Desktop.Controls;
using Swiftlet.Desktop.Html;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests which document <see cref="HtmlBodyView"/> hands to its web view.
/// </summary>
public sealed class HtmlBodyViewTests
{
    /// <summary>
    /// The empty page that replaces a message that is no longer shown.
    /// </summary>
    private static readonly string Blank = HtmlMailDocument.Build(string.Empty);

    /// <summary>
    /// Verifies the browser is told to prefer light colors, because in a dark system theme it paints a black page
    /// between two messages, and that the hardware rendering choice still applies.
    /// </summary>
    /// <param name="current">The arguments already requested.</param>
    /// <param name="hardware">Whether the graphics card may be used.</param>
    /// <param name="expected">The expected command line.</param>
    [Theory]
    [InlineData(null, true, "--blink-settings=preferredColorScheme=1")]
    [InlineData("--lang=en", true, "--lang=en --blink-settings=preferredColorScheme=1")]
    [InlineData(null, false, "--blink-settings=preferredColorScheme=1 --disable-gpu")]
    public void BrowserArguments_Any_PrefersLightColors(string? current, bool hardware, string expected)
    {
        HtmlBodyView.BrowserArguments(current, hardware).Should().Be(expected);
    }

    /// <summary>
    /// Verifies a new document is loaded.
    /// </summary>
    [Fact]
    public void NextDocument_NewDocument_ReturnsIt()
    {
        HtmlBodyView.NextDocument("<p>b</p>", "<p>a</p>").Should().Be("<p>b</p>");
    }

    /// <summary>
    /// Verifies the document that is already shown is not loaded again.
    /// </summary>
    [Fact]
    public void NextDocument_SameDocument_ReturnsNull()
    {
        HtmlBodyView.NextDocument("<p>a</p>", "<p>a</p>").Should().BeNull();
    }

    /// <summary>
    /// Verifies a message without HTML blanks the page, so the previous message cannot show when the view appears again.
    /// </summary>
    [Fact]
    public void NextDocument_DocumentCleared_ReturnsBlankPage()
    {
        HtmlBodyView.NextDocument(null, "<p>a</p>").Should().Be(Blank);
    }

    /// <summary>
    /// Verifies nothing is loaded into a web view that never showed a message.
    /// </summary>
    [Fact]
    public void NextDocument_NothingLoadedAndNoDocument_ReturnsNull()
    {
        HtmlBodyView.NextDocument(null, null).Should().BeNull();
    }

    /// <summary>
    /// Verifies a dark view blanks with a dark page.
    /// </summary>
    [Fact]
    public void NextDocument_DarkDocumentCleared_ReturnsDarkBlankPage()
    {
        HtmlBodyView.NextDocument(null, "<p>a</p>", dark: true)
            .Should().Be(HtmlMailDocument.Build(string.Empty, dark: true));
    }

    /// <summary>
    /// Verifies a blank page is not loaded over a blank page.
    /// </summary>
    [Fact]
    public void NextDocument_AlreadyBlank_ReturnsNull()
    {
        HtmlBodyView.NextDocument(null, Blank).Should().BeNull();
    }
}
