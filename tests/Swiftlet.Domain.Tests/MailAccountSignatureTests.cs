using AwesomeAssertions;
using Swiftlet.Domain.Accounts;

namespace Swiftlet.Domain.Tests;

/// <summary>
/// Tests for the signature of <see cref="MailAccount"/>.
/// </summary>
public class MailAccountSignatureTests
{
    /// <summary>
    /// Creates an account without a signature.
    /// </summary>
    /// <returns>The account.</returns>
    private static MailAccount CreateAccount()
    {
        return MailAccount.Create(
            "Me",
            "me@example.com",
            AuthMethod.Password,
            new ServerEndpoint("imap.example.com", 993, true),
            new ServerEndpoint("smtp.example.com", 465, true),
            DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Verifies a new account has no signature.
    /// </summary>
    [Fact]
    public void Create_NewAccount_HasNoSignature()
    {
        CreateAccount().Signature.Should().BeNull();
    }

    /// <summary>
    /// Verifies surrounding whitespace is removed and blank text means no signature.
    /// </summary>
    [Theory]
    [InlineData("  Best,\nMe \n", "Best,\nMe")]
    [InlineData("   ", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ChangeSignature_Value_TrimsOrClears(string? value, string? expected)
    {
        var account = CreateAccount();
        account.ChangeSignature("Old");

        account.ChangeSignature(value);

        account.Signature.Should().Be(expected);
    }

    /// <summary>
    /// Verifies a signature over the limit is refused and the old one stays.
    /// </summary>
    [Fact]
    public void ChangeSignature_TooLong_ThrowsAndKeepsOldSignature()
    {
        var account = CreateAccount();
        account.ChangeSignature("Old");

        var act = () => account.ChangeSignature(new string('x', MailAccount.MaxSignatureLength + 1));

        act.Should().Throw<ArgumentException>();
        account.Signature.Should().Be("Old");
    }

    /// <summary>
    /// Verifies a signature of exactly the maximum length is accepted.
    /// </summary>
    [Fact]
    public void ChangeSignature_MaximumLength_IsAccepted()
    {
        var account = CreateAccount();

        account.ChangeSignature(new string('x', MailAccount.MaxSignatureLength));

        account.Signature.Should().HaveLength(MailAccount.MaxSignatureLength);
    }
}
