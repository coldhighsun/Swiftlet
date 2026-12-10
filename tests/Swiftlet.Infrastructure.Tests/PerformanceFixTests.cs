using System.Diagnostics;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Swiftlet.Domain.Accounts;
using Swiftlet.Domain.Folders;
using Swiftlet.Domain.Labels;
using Swiftlet.Domain.Messages;
using Swiftlet.Infrastructure.Persistence;
using Swiftlet.Infrastructure.Security;

namespace Swiftlet.Infrastructure.Tests;

/// <summary>
/// Tests for the indexes, batched statements and process handling added to speed up large mailboxes.
/// </summary>
public partial class PerformanceFixTests
{
    /// <summary>
    /// Builds a message for a test.
    /// </summary>
    /// <param name="account">The account.</param>
    /// <param name="folder">The folder.</param>
    /// <param name="uid">The UID.</param>
    /// <param name="subject">The subject.</param>
    /// <param name="sentAt">The sent time.</param>
    /// <returns>The message.</returns>
    private static MailMessage Build(MailAccount account, MailFolder folder, uint uid, string subject, DateTimeOffset sentAt)
    {
        return MailMessage.Create(account.Id, folder.Id, uid, subject, "Alice", "alice@example.com", "me@example.com", sentAt, "body");
    }

    /// <summary>
    /// Renders an EF Core query as SQL with its parameters filled in and returns SQLite's plan for it.
    /// </summary>
    /// <param name="context">The account database.</param>
    /// <param name="query">The query.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The lines of the query plan.</returns>
    private static async Task<IReadOnlyList<string>> PlanAsync(AccountDbContext context, IQueryable<MailMessage> query, CancellationToken cancellationToken)
    {
        var text = query.ToQueryString();
        var sql = new List<string>();
        var parameters = new Dictionary<string, string>();
        foreach (var line in text.Split('\n').Select(l => l.TrimEnd('\r')))
        {
            var parameter = ParameterLine().Match(line);
            if (parameter.Success)
            {
                parameters[parameter.Groups[1].Value] = parameter.Groups[2].Value;
            }
            else if (!line.StartsWith("--", StringComparison.Ordinal))
            {
                sql.Add(line);
            }
        }

        var statement = string.Join('\n', sql);
        foreach (var (name, value) in parameters.OrderByDescending(p => p.Key.Length))
        {
            statement = statement.Replace(name, value, StringComparison.Ordinal);
        }

        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"EXPLAIN QUERY PLAN {statement}";
        var plan = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            plan.Add(reader.GetString(3));
        }

        return plan;
    }

    /// <summary>
    /// Matches the <c>.param set</c> lines EF Core's SQLite provider writes in front of a query.
    /// </summary>
    /// <returns>The compiled regex.</returns>
    [GeneratedRegex(@"^\.param set (@\S+) (.+)$", RegexOptions.None, matchTimeoutMilliseconds: 2000)]
    private static partial Regex ParameterLine();

    /// <summary>
    /// Verifies a page of a folder is read through the sent-time index instead of sorting the whole folder.
    /// </summary>
    [Fact]
    public async Task GetByFolderQuery_UsesSentIndexWithoutSorting()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var context = await db.AccountContextAsync(account.Id, ct);
        var folderId = folder.Id;

        var plan = await PlanAsync(
            context,
            context.Messages.Where(m => m.FolderId == folderId && !m.IsDeletePending).OrderByDescending(m => m.SentAt).Take(50),
            ct);

        string.Join('\n', plan).Should().Contain("IX_Messages_FolderSent").And.NotContain("TEMP B-TREE");
    }

    /// <summary>
    /// Verifies the lookup of messages waiting for a flag push uses the partial index.
    /// </summary>
    [Fact]
    public async Task PendingFlagQuery_UsesPartialIndex()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var context = await db.AccountContextAsync(account.Id, ct);
        var folderId = folder.Id;

        var plan = await PlanAsync(
            context,
            context.Messages.Where(m => m.FolderId == folderId && m.IsFlagSyncPending).OrderBy(m => m.Uid),
            ct);

        string.Join('\n', plan).Should().Contain("IX_Messages_FlagPending");
    }

    /// <summary>
    /// Verifies applying flags to many messages updates the clean ones and leaves pending ones to the user's change.
    /// </summary>
    [Fact]
    public async Task ApplyServerFlagsAsync_ManyMessages_UpdatesCleanRowsAndSkipsPendingRows()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var rows = Enumerable.Range(1, 3).Select(i => Build(account, folder, (uint)i, $"m{i}", DateTimeOffset.UtcNow)).ToList();
        await repository.AddRangeAsync(rows, ct);
        rows[2].SetRead(true);
        await repository.SaveChangesAsync(ct);

        var updated = await repository.ApplyServerFlagsAsync(account.Id, rows.Select(r => r.Id).ToList(), true, true, ct);

        updated.Should().Be(2);
        await using var verify = db.CreateVerifier();
        var states = await verify.Messages().GetFlagStatesAsync(account.Id, folder.Id, ct);
        states.Select(s => (s.IsRead, s.IsFlagged)).Should().Equal((true, true), (true, true), (true, false));
    }

    /// <summary>
    /// Verifies a search term of two emoji (four UTF-16 units, but only two characters) is still found, by the fallback
    /// for terms too short for the trigram index.
    /// </summary>
    [Fact]
    public async Task SearchAsync_TermOfTwoSurrogatePairs_IsFound()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        await repository.AddRangeAsync([Build(account, folder, 1, "party \U0001F600\U0001F600 tonight", DateTimeOffset.UtcNow)], ct);

        var found = await repository.SearchAsync("\U0001F600\U0001F600", account.Id, 0, 10, ct);

        found.Should().ContainSingle();
    }

    /// <summary>
    /// Verifies a label page is cut by date across accounts and arrives complete (attachments and labels), newest first.
    /// </summary>
    [Fact]
    public async Task GetByLabelAsync_SkipAndTake_ReturnsRequestedPageNewestFirst()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var label = Label.Create("Work", "#1E88E5");
        db.Context.Labels.Add(label);
        await db.Context.SaveChangesAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var rows = Enumerable.Range(1, 3).Select(i => Build(account, folder, (uint)i, $"m{i}", now.AddHours(i))).ToList();
        foreach (var row in rows)
        {
            row.AddLabel(label);
        }

        await repository.AddRangeAsync(rows, ct);
        foreach (var row in rows)
        {
            await repository.SaveLabelsAsync(row, ct);
        }

        await using var verify = db.CreateVerifier();
        var page = await verify.Messages().GetByLabelAsync(label.Id, 1, 1, ct);

        page.Should().ContainSingle().Which.Subject.Should().Be("m2");
        page[0].Labels.Should().ContainSingle().Which.Name.Should().Be("Work");
    }

    /// <summary>
    /// Verifies a command that outlives the time limit is ended and reported as a timeout, not left running.
    /// </summary>
    [Fact]
    public async Task RunAsync_TimeLimitPassed_EndsTheCommandWithTimeoutException()
    {
        var (file, arguments) = OperatingSystem.IsWindows()
            ? ("ping", (IReadOnlyList<string>)["-n", "60", "127.0.0.1"])
            : ("sleep", ["60"]);
        var runner = new ProcessCommandRunner(TimeSpan.FromMilliseconds(500));
        var watch = Stopwatch.StartNew();

        var act = async () => await runner.RunAsync(file, arguments, null, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<TimeoutException>();
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(20));
    }

    /// <summary>
    /// Verifies messages that share a sent time keep one fixed order, so pages of a label do not repeat or skip them.
    /// </summary>
    [Fact]
    public async Task GetByLabelAsync_SameSentTime_PagesWithoutRepeatsOrGaps()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await db.SeedAccountAsync(ct);
        var repository = db.CreateMessageRepository();
        var label = Label.Create("Work", "#1E88E5");
        db.Context.Labels.Add(label);
        await db.Context.SaveChangesAsync(ct);
        var sentAt = DateTimeOffset.UtcNow;
        var rows = Enumerable.Range(1, 6).Select(i => Build(account, folder, (uint)i, $"m{i}", sentAt)).ToList();
        foreach (var row in rows)
        {
            row.AddLabel(label);
        }

        await repository.AddRangeAsync(rows, ct);
        foreach (var row in rows)
        {
            await repository.SaveLabelsAsync(row, ct);
        }

        await using var verify = db.CreateVerifier();
        var pages = new List<Guid>();
        for (var skip = 0; skip < 6; skip += 2)
        {
            pages.AddRange((await verify.Messages().GetByLabelAsync(label.Id, skip, 2, ct)).Select(m => m.Id));
        }

        pages.Should().BeEquivalentTo(rows.Select(r => r.Id)).And.OnlyHaveUniqueItems();
    }

    /// <summary>
    /// Verifies cancelling a command ends the child process instead of leaving it running.
    /// </summary>
    [Fact]
    public async Task RunAsync_Cancelled_EndsTheCommandPromptly()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var (file, arguments) = OperatingSystem.IsWindows()
            ? ("ping", (IReadOnlyList<string>)["-n", "60", "127.0.0.1"])
            : ("sleep", ["60"]);
        var runner = new ProcessCommandRunner();
        var watch = Stopwatch.StartNew();

        var run = runner.RunAsync(file, arguments, null, cancellation.Token);
        await Task.Delay(TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var act = async () => await run;

        await act.Should().ThrowAsync<OperationCanceledException>();
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(20));
    }
}
