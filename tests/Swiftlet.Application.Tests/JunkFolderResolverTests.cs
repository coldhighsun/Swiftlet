using AwesomeAssertions;
using Swiftlet.Application.Messages;
using Swiftlet.Domain.Accounts;
using Swiftlet.Domain.Folders;

namespace Swiftlet.Application.Tests;

/// <summary>
/// Tests for <see cref="JunkFolderResolver"/>.
/// </summary>
public class JunkFolderResolverTests
{
    [Fact]
    public void Resolve_NothingChosen_UsesTheJunkRole()
    {
        var account = CreateAccount();
        var junk = CreateFolder(account, "Spam", FolderRole.Junk);

        var result = JunkFolderResolver.Resolve(account, [CreateFolder(account, "INBOX", FolderRole.Inbox), junk]);

        result.Should().BeSameAs(junk);
    }

    [Fact]
    public void Resolve_NothingChosenAndNoJunkRole_ReturnsNull()
    {
        var account = CreateAccount();

        var result = JunkFolderResolver.Resolve(account, [CreateFolder(account, "Spam", FolderRole.Other)]);

        result.Should().BeNull();
    }

    [Fact]
    public void Resolve_FolderChosen_WinsOverTheRole()
    {
        var account = CreateAccount();
        account.ChangeJunkFolder("Bulk");
        var bulk = CreateFolder(account, "Bulk", FolderRole.Other);

        var result = JunkFolderResolver.Resolve(account, [CreateFolder(account, "Spam", FolderRole.Junk), bulk]);

        result.Should().BeSameAs(bulk);
    }

    [Theory]
    [InlineData("Gone")]
    [InlineData("spam")]
    public void Resolve_ChosenFolderMissing_DoesNotFallBack(string chosen)
    {
        var account = CreateAccount();
        account.ChangeJunkFolder(chosen);

        var result = JunkFolderResolver.Resolve(account, [CreateFolder(account, "Spam", FolderRole.Junk)]);

        result.Should().BeNull();
    }

    [Theory]
    [InlineData(FolderRole.Inbox)]
    [InlineData(FolderRole.Sent)]
    [InlineData(FolderRole.Drafts)]
    [InlineData(FolderRole.Trash)]
    [InlineData(FolderRole.Archive)]
    [InlineData(FolderRole.AllMail)]
    public void Resolve_ChosenFolderHoldsMailTheUserKeeps_ReturnsNull(FolderRole role)
    {
        var account = CreateAccount();
        account.ChangeJunkFolder("Mine");

        var result = JunkFolderResolver.Resolve(account, [CreateFolder(account, "Mine", role)]);

        result.Should().BeNull();
    }

    [Fact]
    public void Resolve_ChosenFolderIsTheArchiveFolderToo_ReturnsNull()
    {
        var account = CreateAccount();
        account.ChangeJunkFolder("Done");
        account.ChangeArchiveFolder("Done");

        var result = JunkFolderResolver.Resolve(account, [CreateFolder(account, "Done", FolderRole.Other)]);

        result.Should().BeNull();
    }

    [Theory]
    [InlineData(FolderRole.Junk, true)]
    [InlineData(FolderRole.Other, true)]
    [InlineData(FolderRole.Inbox, false)]
    [InlineData(FolderRole.Trash, false)]
    public void IsUsable_Role_AllowsOnlyFoldersThatMayBeCleaned(FolderRole role, bool expected)
    {
        var account = CreateAccount();

        JunkFolderResolver.IsUsable(CreateFolder(account, "F", role)).Should().Be(expected);
    }

    [Fact]
    public void Resolve_FolderDeletedOnServer_IsIgnored()
    {
        var account = CreateAccount();
        var junk = CreateFolder(account, "Spam", FolderRole.Junk);
        junk.MarkDeletedOnServer();

        var result = JunkFolderResolver.Resolve(account, [junk]);

        result.Should().BeNull();
    }

    [Fact]
    public void Resolve_FolderOfAnotherAccount_IsIgnored()
    {
        var other = CreateAccount();

        var result = JunkFolderResolver.Resolve(CreateAccount(), [CreateFolder(other, "Spam", FolderRole.Junk)]);

        result.Should().BeNull();
    }

    /// <summary>
    /// Creates an account.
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
            DateTimeOffset.UnixEpoch);
    }

    /// <summary>
    /// Creates a folder of an account.
    /// </summary>
    /// <param name="account">The owning account.</param>
    /// <param name="name">The folder name.</param>
    /// <param name="role">The folder role.</param>
    /// <returns>The folder.</returns>
    private static MailFolder CreateFolder(MailAccount account, string name, FolderRole role)
    {
        return MailFolder.Create(account.Id, name, name, role);
    }
}
