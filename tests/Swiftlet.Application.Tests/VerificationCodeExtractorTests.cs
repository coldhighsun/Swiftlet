using AwesomeAssertions;
using Swiftlet.Application.Sync;

namespace Swiftlet.Application.Tests;

/// <summary>
/// Tests for <see cref="VerificationCodeExtractor"/>.
/// </summary>
public class VerificationCodeExtractorTests
{
    /// <summary>
    /// Verifies codes announced by a keyword are found, in English and Chinese.
    /// </summary>
    /// <param name="body">The body text.</param>
    /// <param name="expected">The expected code.</param>
    [Theory]
    [InlineData("Your verification code is 482913. It expires soon.", "482913")]
    [InlineData("Your code: 7741 to sign in", "7741")]
    [InlineData("Your one-time password is 90817265", "90817265")]
    [InlineData("OTP 556677 for your login", "556677")]
    [InlineData("【某某】您的验证码是 123456，5分钟内有效", "123456")]
    [InlineData("验证码:654321，请勿泄露", "654321")]
    [InlineData("驗證碼：908070，請勿告訴他人", "908070")]
    [InlineData("123456 is your security code", "123456")]
    [InlineData("Your confirmation code is AB12CD", "AB12CD")]
    [InlineData("Your login code is G-123456", "123456")]
    [InlineData("Security code: 123 456", "123456")]
    [InlineData("Your verification code is 123-456", "123456")]
    [InlineData("Security notice: 2026 policy update. Your verification code is 112233", "112233")]
    public void Find_KeywordNearCode_ReturnsTheCode(string body, string expected)
    {
        var result = VerificationCodeExtractor.Find("Hello", body);

        result.Should().Be(expected);
    }

    /// <summary>
    /// Verifies a code in the subject is found when the body has none.
    /// </summary>
    [Fact]
    public void Find_CodeInSubject_ReturnsTheCode()
    {
        var result = VerificationCodeExtractor.Find("Your verification code: 305090", "See the web page.");

        result.Should().Be("305090");
    }

    /// <summary>
    /// Verifies numbers without a keyword, or of the wrong shape, are not taken for a code.
    /// </summary>
    /// <param name="body">The body text.</param>
    [Theory]
    [InlineData("Your order 123456 has shipped.")]
    [InlineData("Meeting at 2026 in room 4021")]
    [InlineData("Your verification code is on its way. Call 13812345678 for help.")]
    [InlineData("Verification code: not available, total $123456")]
    [InlineData("Verification code expired, version 1.2345 released")]
    [InlineData("Verification code 12 is too short")]
    [InlineData("Verification code 123456789 is too long")]
    [InlineData("Call 555-1234 for the verification code")]
    [InlineData("Zip code: 90210")]
    [InlineData("Use promo code: SAVE2024 at checkout")]
    [InlineData("Country code: 8613")]
    [InlineData("Verification code sent on December 10, 2026")]
    [InlineData("Your verification code arrives within 1800 seconds")]
    [InlineData("Verification code valid for 10 minutes")]
    [InlineData("Verification code 1234.5678")]
    [InlineData("Verification code 1234:56")]
    public void Find_NoCodeOrNotACode_ReturnsNull(string body)
    {
        var result = VerificationCodeExtractor.Find("Hello", body);

        result.Should().BeNull();
    }

    /// <summary>
    /// Verifies the number nearest to the keyword wins over a farther one.
    /// </summary>
    [Fact]
    public void Find_SeveralNumbers_ReturnsTheNearestToTheKeyword()
    {
        var result = VerificationCodeExtractor.Find(null, "Order 99887766 placed. Your verification code is 112233.");

        result.Should().Be("112233");
    }

    /// <summary>
    /// Verifies missing input gives no code.
    /// </summary>
    [Fact]
    public void Find_NoInput_ReturnsNull()
    {
        VerificationCodeExtractor.Find(null, null).Should().BeNull();
        VerificationCodeExtractor.Find("", "  ").Should().BeNull();
    }

    /// <summary>
    /// Verifies only the beginning of a long body is searched.
    /// </summary>
    [Fact]
    public void Find_CodeBeyondTheSearchedBeginning_ReturnsNull()
    {
        var body = new string('x', 5000) + " verification code 123456";

        var result = VerificationCodeExtractor.Find("Hello", body);

        result.Should().BeNull();
    }

    /// <summary>
    /// Verifies a subject that announces a code and a body that is only the code are put together.
    /// </summary>
    [Fact]
    public void Find_KeywordInSubjectAndCodeAloneInBody_ReturnsTheCode()
    {
        var result = VerificationCodeExtractor.Find("Your verification code", "482913\n\nThis code expires in 10 minutes.");

        result.Should().Be("482913");
    }

    /// <summary>
    /// Verifies a body number is not taken when the subject has no keyword either.
    /// </summary>
    [Fact]
    public void Find_NoKeywordAnywhere_IgnoresANumberAloneInTheBody()
    {
        var result = VerificationCodeExtractor.Find("Receipt", "482913\n\nThanks.");

        result.Should().BeNull();
    }

    /// <summary>
    /// Verifies the keyword windows: 40 characters after the keyword still count, 41 do not.
    /// </summary>
    /// <param name="gap">The number of characters between keyword and code.</param>
    /// <param name="found">Whether the code is expected.</param>
    [Theory]
    [InlineData(40, true)]
    [InlineData(41, false)]
    public void Find_CodeAfterKeyword_HonoursTheWindow(int gap, bool found)
    {
        var body = "verification code" + new string(' ', gap) + "112233";

        var result = VerificationCodeExtractor.Find(null, body);

        result.Should().Be(found ? "112233" : null);
    }

    /// <summary>
    /// Verifies the body is searched up to exactly 2000 characters.
    /// </summary>
    [Fact]
    public void Find_CodeEndingAtTheSearchLimit_IsFoundButNotOneCrossingIt()
    {
        var inside = new string('x', 2000 - "verification code 123456".Length) + "verification code 123456";
        var crossing = new string('x', 2000 - "verification code 123456".Length + 4) + "verification code 123456";

        VerificationCodeExtractor.Find(null, inside).Should().Be("123456");
        VerificationCodeExtractor.Find(null, crossing).Should().BeNull();
    }

    /// <summary>
    /// Verifies a summary does not print the code when it is logged by mistake.
    /// </summary>
    [Fact]
    public void NewMailSummary_ToString_DoesNotContainTheCode()
    {
        var summary = new NewMailSummary(
            "Bank", "bank@example.com", "Code", DateTimeOffset.UnixEpoch, Guid.NewGuid(), Guid.NewGuid(), "Text",
            VerificationCode: "482913");

        summary.ToString().Should().NotContain("482913");
    }
}
