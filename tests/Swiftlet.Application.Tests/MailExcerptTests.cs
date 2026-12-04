using AwesomeAssertions;
using Swiftlet.Application.Sync;

namespace Swiftlet.Application.Tests;

/// <summary>
/// Tests for <see cref="MailExcerpt"/>.
/// </summary>
public class MailExcerptTests
{
    /// <summary>
    /// Verifies missing or blank text gives an empty excerpt.
    /// </summary>
    /// <param name="text">The body text.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n \t\r\n ")]
    public void Build_NoText_ReturnsEmpty(string? text)
    {
        var result = MailExcerpt.Build(text);

        result.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies line breaks stay while spaces inside a line collapse.
    /// </summary>
    [Fact]
    public void Build_MultipleLines_KeepsLineBreaksAndCollapsesSpaces()
    {
        var result = MailExcerpt.Build("Hello   Bob,\r\nSee  you\tsoon.");

        result.Should().Be("Hello Bob,\nSee you soon.");
    }

    /// <summary>
    /// Verifies leading blank lines go and runs of blank lines shrink to one.
    /// </summary>
    [Fact]
    public void Build_BlankLineRuns_ShrinksThemToOne()
    {
        var result = MailExcerpt.Build("\n\nHi\n\n\n\nBye\n\n");

        result.Should().Be("Hi\n\nBye");
    }

    /// <summary>
    /// Verifies the excerpt stops after the maximum number of lines.
    /// </summary>
    [Fact]
    public void Build_ManyLines_StopsAtMaxLines()
    {
        var text = string.Join('\n', Enumerable.Range(1, 30).Select(i => $"line {i}"));

        var result = MailExcerpt.Build(text);

        result.Split('\n').Should().HaveCount(MailExcerpt.MaxLines);
        result.Should().StartWith("line 1\n");
    }

    /// <summary>
    /// Verifies a very long line is cut at the maximum length.
    /// </summary>
    [Fact]
    public void Build_LongLine_CutsAtMaxLength()
    {
        var result = MailExcerpt.Build(new string('a', 5000));

        result.Should().HaveLength(MailExcerpt.MaxLength);
    }

    /// <summary>
    /// Verifies a cut never leaves half of a surrogate pair at the end.
    /// </summary>
    [Fact]
    public void Build_CutInsideSurrogatePair_DropsTheWholePair()
    {
        var text = new string('a', MailExcerpt.MaxLength - 1) + "\U0001F600" + "tail";

        var result = MailExcerpt.Build(text);

        result.Should().Be(new string('a', MailExcerpt.MaxLength - 1));
        char.IsHighSurrogate(result[^1]).Should().BeFalse();
    }

    /// <summary>
    /// Verifies a huge body is accepted and still gives a bounded excerpt.
    /// </summary>
    [Fact]
    public void Build_HugeBody_ReturnsBoundedExcerpt()
    {
        var text = string.Join('\n', Enumerable.Repeat("some words in a line", 200_000));

        var result = MailExcerpt.Build(text);

        result.Length.Should().BeLessThanOrEqualTo(MailExcerpt.MaxLength);
        result.Should().StartWith("some words in a line");
    }

    /// <summary>
    /// Verifies the length limit applies when it is reached before the line limit.
    /// </summary>
    [Fact]
    public void Build_ShortLinesOfLongText_StopsAtMaxLength()
    {
        var text = string.Join('\n', Enumerable.Repeat(new string('b', 300), 3));

        var result = MailExcerpt.Build(text);

        result.Should().HaveLength(MailExcerpt.MaxLength);
    }

    /// <summary>
    /// Verifies a lone carriage return counts as a line break.
    /// </summary>
    [Fact]
    public void Build_CarriageReturnOnly_BreaksLines()
    {
        var result = MailExcerpt.Build("one\rtwo");

        result.Should().Be("one\ntwo");
    }

    /// <summary>
    /// Verifies small pictures are left out of the attachment names while documents and large pictures stay.
    /// </summary>
    [Fact]
    public void AttachmentNames_SmallImages_AreLeftOut()
    {
        var result = MailExcerpt.AttachmentNames(
        [
            ("logo.png", "image/png", 4_000),
            ("photo.jpg", "IMAGE/JPEG", 2_000_000),
            ("menu.pdf", "application/pdf", 1_000),
        ]);

        result.Should().Equal("photo.jpg", "menu.pdf");
    }
}
