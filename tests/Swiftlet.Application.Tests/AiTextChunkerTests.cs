using AwesomeAssertions;
using Swiftlet.Application.Ai;

namespace Swiftlet.Application.Tests;

/// <summary>
/// Tests the cutting of long texts into parts.
/// </summary>
public sealed class AiTextChunkerTests
{
    /// <summary>
    /// A text within the limit stays in one part.
    /// </summary>
    [Fact]
    public void Split_ShortText_ReturnsOnePart()
    {
        AiTextChunker.Split("short", 10).Should().Equal(new AiTextChunk("short", string.Empty));
    }

    /// <summary>
    /// A blank line is preferred over a later line break, and the whitespace becomes the separator.
    /// </summary>
    [Fact]
    public void Split_BlankLine_IsPreferred()
    {
        var chunks = AiTextChunker.Split("first block\n\nnext\n  more text here", 22);

        chunks[0].Should().Be(new AiTextChunk("first block", "\n\n"));
    }

    /// <summary>
    /// Without a blank line the cut is at a line break, and indentation stays in the separator.
    /// </summary>
    [Fact]
    public void Split_LineBreak_KeepsIndentationInTheSeparator()
    {
        var chunks = AiTextChunker.Split("one two three\n    four five", 20);

        chunks.Should().Equal(
            new AiTextChunk("one two three", "\n    "),
            new AiTextChunk("four five", string.Empty));
    }

    /// <summary>
    /// A sentence end is preferred over a space, also in Chinese, which has no space.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="first">The first part expected.</param>
    [Theory]
    [InlineData("It rained. Then it stopped again", "It rained.")]
    [InlineData("今天下雨了很久。后来停了又开始下", "今天下雨了很久。")]
    public void Split_SentenceEnd_IsPreferred(string text, string first)
    {
        AiTextChunker.Split(text, 14)[0].Text.Should().Be(first);
    }

    /// <summary>
    /// Without any place to cut, the limit is used but a surrogate pair is not split.
    /// </summary>
    [Fact]
    public void Split_NoBoundary_DoesNotSplitASurrogatePair()
    {
        var chunks = AiTextChunker.Split("abc😀def", 4);

        chunks[0].Text.Should().Be("abc");
        chunks[1].Text.Should().StartWith("😀");
    }

    /// <summary>
    /// Whatever the text, the parts and separators give it back and no part is longer than the limit.
    /// </summary>
    /// <param name="limit">The limit.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(40)]
    public void Split_AnyLimit_LosesNothing(int limit)
    {
        var text = "  Subject line.\n\nA paragraph with several words, 中文没有空格。Another one!\n\n\n\ttabbed   end  ";

        var chunks = AiTextChunker.Split(text, limit);

        string.Concat(chunks.Select(c => c.Text + c.Separator)).Should().Be(text);
        chunks.Should().OnlyContain(c => c.Text.Length <= limit);
    }

    /// <summary>
    /// Only a wide sentence mark counts as a sentence end without a space.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="expected">Whether it ends such a sentence.</param>
    [Theory]
    [InlineData("下雨了。", true)]
    [InlineData("真的？", true)]
    [InlineData("It rained.", false)]
    [InlineData("https://example.com/abc", false)]
    [InlineData("", false)]
    public void EndsWideSentence_Text_TellsWhetherASpaceIsMissing(string text, bool expected)
    {
        AiTextChunker.EndsWideSentence(text).Should().Be(expected);
    }
}
