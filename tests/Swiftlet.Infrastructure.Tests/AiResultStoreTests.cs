using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Swiftlet.Application.Ai;
using Swiftlet.Domain.Messages;
using Swiftlet.Infrastructure.Persistence;

namespace Swiftlet.Infrastructure.Tests;

/// <summary>
/// Tests the AI answers kept in the account database.
/// </summary>
public sealed class AiResultStoreTests : IAsyncLifetime
{
    /// <summary>
    /// The database.
    /// </summary>
    private TestDatabase _database = null!;

    /// <summary>
    /// The seeded message.
    /// </summary>
    private MailMessage _message = null!;

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        _database = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await _database.SeedAccountAsync(ct);
        _message = MailMessage.Create(
            account.Id, folder.Id, 1, "s", "A", "a@example.com", "r", DateTimeOffset.UtcNow, "body");
        await _database.CreateMessageRepository().AddAsync(_message, ct);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _database.DisposeAsync();
    }

    /// <summary>
    /// An answer comes back as it was stored, with its HTML and Chinese text.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SaveAndGet_Answer_RoundTrips()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = _database.CreateAiResultStore();
        var result = new AiResult("你好，世界", true, false, "<p>你好</p>", 2);

        await store.SaveAsync(_message.AccountId, _message.Id, AiMessageTask.Translate, AiLanguage.SimplifiedChinese, result, ct);

        var loaded = await _database.CreateAiResultStore().GetAsync(
            _message.AccountId, _message.Id, AiMessageTask.Translate, AiLanguage.SimplifiedChinese, ct);
        loaded.Should().Be(result);
    }

    /// <summary>
    /// A later answer replaces the earlier one for the same message, task and language only.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Save_SameKey_ReplacesOnlyThatAnswer()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = _database.CreateAiResultStore();
        await store.SaveAsync(_message.AccountId, _message.Id, AiMessageTask.Summarize, AiLanguage.English, new AiResult("one", false, false), ct);
        await store.SaveAsync(_message.AccountId, _message.Id, AiMessageTask.Summarize, AiLanguage.TraditionalChinese, new AiResult("other", false, false), ct);

        await store.SaveAsync(_message.AccountId, _message.Id, AiMessageTask.Summarize, AiLanguage.English, new AiResult("two", false, true), ct);

        (await store.GetAsync(_message.AccountId, _message.Id, AiMessageTask.Summarize, AiLanguage.English, ct))
            .Should().Be(new AiResult("two", false, true));
        (await store.GetAsync(_message.AccountId, _message.Id, AiMessageTask.Summarize, AiLanguage.TraditionalChinese, ct))
            .Should().Be(new AiResult("other", false, false));
        (await store.GetAsync(_message.AccountId, _message.Id, AiMessageTask.Translate, AiLanguage.English, ct)).Should().BeNull();
    }

    /// <summary>
    /// Deleting the message removes its answers.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task DeleteMessage_RemovesItsAnswers()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = _database.CreateAiResultStore();
        await store.SaveAsync(_message.AccountId, _message.Id, AiMessageTask.Summarize, AiLanguage.English, new AiResult("one", false, false), ct);

        await _database.CreateMessageRepository().DeleteAsync(_message.AccountId, _message.Id, ct);

        (await store.GetAsync(_message.AccountId, _message.Id, AiMessageTask.Summarize, AiLanguage.English, ct)).Should().BeNull();
        await using var context = await _database.Factory.CreateAsync(_message.AccountId, ct);
        (await context.AiResults.CountAsync(ct)).Should().Be(0);
    }

    /// <summary>
    /// A database of an earlier version gets the table, with the same behaviour, and running it again changes nothing.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Initialize_DatabaseWithoutTable_AddsItIdempotently()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = await _database.Factory.CreateAsync(_message.AccountId, ct);
        await context.Database.ExecuteSqlRawAsync("DROP TABLE AiResults;", ct);

        await SqliteSchemaInitializer.InitializeAccountAsync(context, ct);
        await SqliteSchemaInitializer.InitializeAccountAsync(context, ct);

        var store = _database.CreateAiResultStore();
        await store.SaveAsync(_message.AccountId, _message.Id, AiMessageTask.Translate, AiLanguage.English, new AiResult("t", false, false, "<p>t</p>"), ct);
        (await store.GetAsync(_message.AccountId, _message.Id, AiMessageTask.Translate, AiLanguage.English, ct))!.Html
            .Should().Be("<p>t</p>");
        await _database.CreateMessageRepository().DeleteAsync(_message.AccountId, _message.Id, ct);
        (await context.AiResults.CountAsync(ct)).Should().Be(0, "the in-place table cascades like the mapped one");
    }

    /// <summary>
    /// A failed save (the message is gone) leaves the earlier answers alone and does not break the next save.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Save_MessageMissing_FailsWithoutDisturbingOthers()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = _database.CreateAiResultStore();
        await store.SaveAsync(_message.AccountId, _message.Id, AiMessageTask.Summarize, AiLanguage.English, new AiResult("one", false, false), ct);

        var act = () => store.SaveAsync(
            _message.AccountId, Guid.NewGuid(), AiMessageTask.Summarize, AiLanguage.English, new AiResult("lost", false, false), ct);

        await act.Should().ThrowAsync<Exception>();
        await store.SaveAsync(_message.AccountId, _message.Id, AiMessageTask.Summarize, AiLanguage.English, new AiResult("two", false, false), ct);
        (await store.GetAsync(_message.AccountId, _message.Id, AiMessageTask.Summarize, AiLanguage.English, ct))
            .Should().Be(new AiResult("two", false, false));
    }

    /// <summary>
    /// Saving the same answer from several places at once ends with exactly one row.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Save_SameKeyInParallel_KeepsOneRow()
    {
        var ct = TestContext.Current.CancellationToken;
        var saves = Enumerable.Range(0, 4).Select(async i =>
        {
            await Task.Yield();
            try
            {
                await _database.CreateAiResultStore().SaveAsync(
                    _message.AccountId, _message.Id, AiMessageTask.Summarize, AiLanguage.English, new AiResult($"v{i}", false, false), ct);
            }
            catch (Exception)
            {
                // A save that loses the race may fail; what matters is that the table stays consistent.
            }
        });
        await Task.WhenAll(saves);

        await using var context = await _database.Factory.CreateAsync(_message.AccountId, ct);
        (await context.AiResults.CountAsync(ct)).Should().Be(1);
    }
}
