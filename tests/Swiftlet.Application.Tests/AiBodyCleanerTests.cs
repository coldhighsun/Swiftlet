using AwesomeAssertions;
using Swiftlet.Application.Ai;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Application.Tests;

/// <summary>
/// Tests the removal of invisible characters and quoted earlier messages before a body is sent to an AI service.
/// </summary>
public sealed class AiBodyCleanerTests
{
    /// <summary>
    /// Zero-width padding characters are removed.
    /// </summary>
    [Fact]
    public void RemoveInvisible_ZeroWidthCharacters_RemovesThem()
    {
        var text = "Hel\u200Blo\u2060 \uFEFFwor\u034F\u00ADld\u180E";

        var result = AiBodyCleaner.RemoveInvisible(text);

        result.Should().Be("Hello world");
    }

    /// <summary>
    /// A run of joiners used as preview padding is removed.
    /// </summary>
    [Fact]
    public void RemoveInvisible_JoinerPadding_RemovesTheRun()
    {
        var text = "Preview\u200C\u00A0\u200C\u00A0\u200D\u200C end";

        var result = AiBodyCleaner.RemoveInvisible(text);

        result.Should().Be("Preview end");
    }

    /// <summary>
    /// A single joiner inside an emoji sequence is kept.
    /// </summary>
    [Fact]
    public void RemoveInvisible_EmojiJoiner_KeepsIt()
    {
        var text = "\U0001F468\u200D\U0001F469";

        var result = AiBodyCleaner.RemoveInvisible(text);

        result.Should().Be(text);
    }

    /// <summary>
    /// Lines starting with a quote mark and the announcing line are removed.
    /// </summary>
    [Fact]
    public void RemoveQuotes_QuotedBlock_RemovesBlockAndAttribution()
    {
        var text = "Sounds good.\n\nOn Mon, Jan 5, 2026 at 9:00 AM Bob <bob@example.com> wrote:\n> Can we meet?\n>> Earlier\n> Thanks\n";

        var result = AiBodyCleaner.RemoveQuotes(text);

        result.Should().Be("Sounds good.");
    }

    /// <summary>
    /// Quotes with answers between them (inline reply) are kept, so each answer stays next to its question.
    /// </summary>
    [Fact]
    public void RemoveQuotes_InlineReply_KeepsQuotesAndAnswers()
    {
        var text = "> Can we meet Tue?\nYes.\n> Budget OK?\nNo, too high.";

        var result = AiBodyCleaner.RemoveQuotes(text);

        result.Should().Be(text);
    }

    /// <summary>
    /// A quote above the new text (bottom posting) is kept, and only the trailing block is removed.
    /// </summary>
    [Fact]
    public void RemoveQuotes_QuoteMiddleAndTrailingBlock_RemovesOnlyTrailingBlock()
    {
        var text = "> Question?\nAnswer.\n\nBob wrote:\n> Later quote";

        var result = AiBodyCleaner.RemoveQuotes(text);

        result.Should().Be("> Question?\nAnswer.");
    }

    /// <summary>
    /// A plain sentence starting with "On" above the announcing line is not part of the announcement.
    /// </summary>
    [Fact]
    public void RemoveQuotes_ProseLineAboveAttribution_KeepsTheProse()
    {
        var text = "On the other hand, I disagree.\nBob wrote:\n> Ship it";

        var result = AiBodyCleaner.RemoveQuotes(text);

        result.Should().Be("On the other hand, I disagree.");
    }

    /// <summary>
    /// A sentence that merely contains "wrote" above a quote is not an announcement.
    /// </summary>
    [Fact]
    public void RemoveQuotes_SentenceWithWroteAboveQuote_KeepsTheSentence()
    {
        var text = "On Friday she wrote a long report.\n> Quoted";

        var result = AiBodyCleaner.RemoveQuotes(text);

        result.Should().Be("On Friday she wrote a long report.");
    }

    /// <summary>
    /// A forwarded message keeps the content below the marker, in the QQ and Outlook styles.
    /// </summary>
    /// <param name="separator">The text between the note and the content.</param>
    [Theory]
    [InlineData("------------------ 原始邮件 ------------------")]
    [InlineData("-----Original Message-----")]
    [InlineData("________________________________")]
    public void RemoveQuotes_ForwardWithMarker_KeepsContent(string separator)
    {
        var text = $"FYI\n\n{separator}\nFrom: Bob\nSent: Monday\n\nThe plan.";

        var result = AiBodyCleaner.RemoveQuotes(text, isForward: true);

        result.Should().Be(text);
    }

    /// <summary>
    /// Forward prefixes of a subject are recognised, reply prefixes are not.
    /// </summary>
    /// <param name="subject">The subject.</param>
    /// <param name="expected">Whether it is a forward.</param>
    [Theory]
    [InlineData("Fwd: Plan", true)]
    [InlineData("FW: Plan", true)]
    [InlineData("转发：计划", true)]
    [InlineData("轉發: 計劃", true)]
    [InlineData("Re: Plan", false)]
    [InlineData("Forward looking statement", false)]
    public void IsForwardSubject_Prefix_DetectsForward(string subject, bool expected)
    {
        var result = AiBodyCleaner.IsForwardSubject(subject);

        result.Should().Be(expected);
    }

    /// <summary>
    /// An announcement wrapped onto two lines is removed as a whole.
    /// </summary>
    [Fact]
    public void RemoveQuotes_WrappedAttribution_RemovesBothLines()
    {
        var text = "Yes.\n\nOn Mon, Jan 5, 2026 at 9:00 AM Bob\n<bob@example.com> wrote:\n> Question?";

        var result = AiBodyCleaner.RemoveQuotes(text);

        result.Should().Be("Yes.");
    }

    /// <summary>
    /// The Chinese announcement line is removed.
    /// </summary>
    [Fact]
    public void RemoveQuotes_ChineseAttribution_RemovesIt()
    {
        var text = "好的。\n\n在 2026年1月5日 09:00，Bob <bob@example.com> 写道：\n> 能开会吗？";

        var result = AiBodyCleaner.RemoveQuotes(text);

        result.Should().Be("好的。");
    }

    /// <summary>
    /// Everything after an "original message" marker is removed.
    /// </summary>
    /// <param name="marker">The marker line.</param>
    [Theory]
    [InlineData("-----Original Message-----")]
    [InlineData("------------------ 原始邮件 ------------------")]
    public void RemoveQuotes_OriginalMessageMarker_CutsTheRest(string marker)
    {
        var text = $"Reply text.\n\n{marker}\nFrom: Bob\nSent: Monday\n\nOld text";

        var result = AiBodyCleaner.RemoveQuotes(text);

        result.Should().Be("Reply text.");
    }

    /// <summary>
    /// The Outlook separator followed by a header block cuts the rest.
    /// </summary>
    [Fact]
    public void RemoveQuotes_OutlookHeaderBlock_CutsTheRest()
    {
        var text = "Reply text.\n\n________________________________\nFrom: Bob\nSent: Monday\n\nOld text";

        var result = AiBodyCleaner.RemoveQuotes(text);

        result.Should().Be("Reply text.");
    }

    /// <summary>
    /// A forwarded message is not an earlier reply and stays.
    /// </summary>
    [Fact]
    public void RemoveQuotes_ForwardedMessage_KeepsIt()
    {
        var text = "FYI\n\n---------- Forwarded message ---------\nFrom: Bob\nSubject: Plan\n\nThe plan.";

        var result = AiBodyCleaner.RemoveQuotes(text);

        result.Should().Be(text);
    }

    /// <summary>
    /// A line that only mentions "wrote:" without quotes below it stays.
    /// </summary>
    [Fact]
    public void RemoveQuotes_AttributionWithoutQuote_KeepsIt()
    {
        var text = "Bob wrote:\nplain text, no quote";

        var result = AiBodyCleaner.RemoveQuotes(text);

        result.Should().Be(text);
    }

    /// <summary>
    /// A body that consists only of quotes is not emptied.
    /// </summary>
    [Fact]
    public void Clean_OnlyQuotes_KeepsTheQuotedText()
    {
        var result = AiBodyCleaner.Clean("> Only quoted\n> text");

        result.Should().Be("> Only quoted\n> text");
    }

    /// <summary>
    /// The content of a forwarded message below its marker is sent.
    /// </summary>
    [Fact]
    public void Build_ForwardWithMarker_SendsTheForwardedContent()
    {
        var message = MailMessage.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            1,
            "Fwd: Plan",
            "Alice",
            "alice@example.com",
            "bob@example.com",
            new DateTimeOffset(2026, 1, 2, 3, 4, 0, TimeSpan.Zero),
            "FYI\n\n------------------ 原始邮件 ------------------\nThe plan.");

        var content = AiContentBuilder.Build(message, 1_000);

        content.Text.Should().Contain("The plan.");
    }

    /// <summary>
    /// The body of a message sent to the AI has neither quotes nor invisible characters.
    /// </summary>
    [Fact]
    public void Build_ReplyWithQuoteAndPadding_SendsOnlyTheNewText()
    {
        var message = MailMessage.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            1,
            "Re: Plan",
            "Alice",
            "alice@example.com",
            "bob@example.com",
            new DateTimeOffset(2026, 1, 2, 3, 4, 0, TimeSpan.Zero),
            "Agreed.\u200B\u200B\r\n\r\nOn Mon, Bob <bob@example.com> wrote:\r\n> Shall we?\r\n");

        var content = AiContentBuilder.Build(message, 1_000);

        content.Text.Should().EndWith($"\n\nAgreed.\n</{content.Tag}>");
        content.Text.Should().NotContain("Shall we").And.NotContain("\u200B");
    }
}
