using System.Threading.Channels;
using AwesomeAssertions;
using Swiftlet.Application.Ai;
using Swiftlet.Application.Messages;
using Swiftlet.Desktop.Services;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests <see cref="AiJobRegistry"/> and <see cref="AiJob"/>.
/// </summary>
public sealed class AiJobRegistryTests : IDisposable
{
    /// <summary>
    /// The dispatcher.
    /// </summary>
    private readonly FakeDispatcher _dispatcher = new();

    /// <summary>
    /// The settings.
    /// </summary>
    private readonly DisabledAiSettings _settings = new();

    /// <summary>
    /// The account every message belongs to.
    /// </summary>
    private readonly Guid _account = Guid.NewGuid();

    /// <summary>
    /// The channels the requests read their answers from, by message.
    /// </summary>
    private readonly Dictionary<Guid, Channel<AiOutput>> _sources = [];

    /// <summary>
    /// The registry under test.
    /// </summary>
    private readonly AiJobRegistry _registry;

    /// <summary>
    /// Initializes a new instance of the <see cref="AiJobRegistryTests"/> class with AI ready and answers that wait.
    /// </summary>
    public AiJobRegistryTests()
    {
        _settings.SetAi(AiAssistViewModelTests.Ready());
        _dispatcher.OnStream<SummarizeMessageQuery, AiOutput>((query, token) => Source(query.MessageId).Reader.ReadAllAsync(token));
        _dispatcher.OnStream<TranslateMessageQuery, AiOutput>((query, token) => Source(query.MessageId).Reader.ReadAllAsync(token));
        _registry = new AiJobRegistry(_dispatcher, TestLocalizer.English(), _settings, new FakeUiThread());
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _registry.Dispose();
    }

    /// <summary>
    /// A job goes on without anyone looking at it, collects the answer, and is found again afterwards.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Start_NobodyAttached_CollectsTheAnswerAndKeepsTheJob()
    {
        var message = Guid.NewGuid();
        var job = _registry.Start(_account, message, AiMessageTask.Summarize, AiLanguage.English, fresh: false);

        await Source(message).Writer.WriteAsync(new AiOutput(AiOutputKind.Text, "done"), TestContext.Current.CancellationToken);
        Source(message).Writer.TryComplete();
        await job.Completion;

        job.State.Should().Be(AiJobState.Completed);
        job.Text.Should().Be("done");
        _registry.Find(message).Should().BeSameAs(job);
    }

    /// <summary>
    /// The same task for the same message is shared while it lives, unless a fresh answer is wanted; another language or
    /// task replaces it.
    /// </summary>
    [Fact]
    public void Start_SameTaskWhileLive_SharesTheJobAndOtherTasksReplaceIt()
    {
        var message = Guid.NewGuid();
        var first = _registry.Start(_account, message, AiMessageTask.Translate, AiLanguage.English, fresh: false);

        _registry.Start(_account, message, AiMessageTask.Translate, AiLanguage.English, fresh: false).Should().BeSameAs(first);
        _dispatcher.Sent<TranslateMessageQuery>().Should().ContainSingle();

        var other = _registry.Start(_account, message, AiMessageTask.Translate, AiLanguage.SimplifiedChinese, fresh: false);
        other.Should().NotBeSameAs(first);
        first.State.Should().Be(AiJobState.Stopped);
        first.Notices.Should().BeEmpty("a replaced job was not stopped by the user");
        _registry.Find(message).Should().BeSameAs(other);

        var fresh = _registry.Start(_account, message, AiMessageTask.Translate, AiLanguage.SimplifiedChinese, fresh: true);
        fresh.Should().NotBeSameAs(other);
        _dispatcher.Sent<TranslateMessageQuery>().Select(q => q.Fresh).Should().Equal(false, false, true);
    }

    /// <summary>
    /// Only <see cref="AiJobRegistry.MaxRunning"/> jobs ask the service; the others start in the order they came.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Start_MoreThanTheLimit_QueuesTheRestInOrder()
    {
        var messages = Enumerable.Range(0, AiJobRegistry.MaxRunning + 2).Select(_ => Guid.NewGuid()).ToArray();
        var jobs = messages
            .Select(m => _registry.Start(_account, m, AiMessageTask.Summarize, AiLanguage.English, fresh: false))
            .ToArray();

        jobs.Take(AiJobRegistry.MaxRunning).Should().OnlyContain(j => j.State == AiJobState.Running);
        jobs.Skip(AiJobRegistry.MaxRunning).Should().OnlyContain(j => j.State == AiJobState.Queued);
        _dispatcher.Sent<SummarizeMessageQuery>().Should().HaveCount(AiJobRegistry.MaxRunning);

        Source(messages[0]).Writer.TryComplete();
        await jobs[0].Completion;
        await WaitUntilAsync(() => jobs[AiJobRegistry.MaxRunning].State == AiJobState.Running);

        jobs[AiJobRegistry.MaxRunning + 1].State.Should().Be(AiJobState.Queued, "only one place became free");
        _dispatcher.Sent<SummarizeMessageQuery>().Select(q => q.MessageId).Should().Equal(
            messages.Take(AiJobRegistry.MaxRunning + 1));
    }

    /// <summary>
    /// A job that waits can be stopped, never asks the service, and does not take a place.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Dismiss_QueuedJob_NeverRuns()
    {
        var running = Enumerable.Range(0, AiJobRegistry.MaxRunning)
            .Select(_ => _registry.Start(_account, Guid.NewGuid(), AiMessageTask.Summarize, AiLanguage.English, fresh: false))
            .ToArray();
        var waiting = _registry.Start(_account, Guid.NewGuid(), AiMessageTask.Summarize, AiLanguage.English, fresh: false);
        var last = _registry.Start(_account, Guid.NewGuid(), AiMessageTask.Summarize, AiLanguage.English, fresh: false);

        _registry.Dismiss(waiting);
        await waiting.Completion;
        Source(running[0].MessageId).Writer.TryComplete();
        await running[0].Completion;
        await WaitUntilAsync(() => last.State == AiJobState.Running);

        waiting.State.Should().Be(AiJobState.Stopped);
        _registry.Find(waiting.MessageId).Should().BeNull();
        _dispatcher.Sent<SummarizeMessageQuery>().Should().NotContain(q => q.MessageId == waiting.MessageId);
    }

    /// <summary>
    /// A stop by the user cancels the request and marks the answer.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Stop_RunningJob_CancelsAndMarksTheAnswer()
    {
        var job = _registry.Start(_account, Guid.NewGuid(), AiMessageTask.Summarize, AiLanguage.English, fresh: false);

        job.Stop(withNotice: true);
        await job.Completion;

        job.State.Should().Be(AiJobState.Stopped);
        job.Notices.Should().Equal(AiNotice.Stopped);
        job.Error.Should().BeNull();
    }

    /// <summary>
    /// A message that is deleted ends its job, and nobody can come back to it.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Run_MessageRemoved_EndsTheJobAndForgetsIt()
    {
        var message = Guid.NewGuid();
        var job = _registry.Start(_account, message, AiMessageTask.Translate, AiLanguage.English, fresh: false);

        Source(message).Writer.TryComplete(new MessageRemovedException());
        await job.Completion;

        job.State.Should().Be(AiJobState.Removed);
        _registry.Find(message).Should().BeNull();
    }

    /// <summary>
    /// A feature that loses its service ends its jobs, and the others go on.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task AiChanged_FeatureUnassigned_StopsOnlyItsJobs()
    {
        var summary = _registry.Start(_account, Guid.NewGuid(), AiMessageTask.Summarize, AiLanguage.English, fresh: false);
        var translation = _registry.Start(_account, Guid.NewGuid(), AiMessageTask.Translate, AiLanguage.English, fresh: false);

        _settings.SetAi(_settings.Ai with { Assignments = _settings.Ai.Assignments with { Summary = null } });
        await summary.Completion;

        summary.State.Should().Be(AiJobState.Stopped);
        _registry.Find(summary.MessageId).Should().BeNull();
        translation.State.Should().Be(AiJobState.Running);
    }

    /// <summary>
    /// A failing request ends the job with the problem, and the next job starts.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Run_ServiceFails_EndsFailedAndFreesThePlace()
    {
        var failing = Guid.NewGuid();
        var job = _registry.Start(_account, failing, AiMessageTask.Summarize, AiLanguage.English, fresh: false);

        Source(failing).Writer.TryComplete(new AiException(AiFailure.Network));
        await job.Completion;

        job.State.Should().Be(AiJobState.Failed);
        job.Error.Should().NotBeNull();
        var next = _registry.Start(_account, Guid.NewGuid(), AiMessageTask.Summarize, AiLanguage.English, fresh: false);
        next.State.Should().Be(AiJobState.Running);
    }

    /// <summary>
    /// Only the latest ended jobs are kept.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Start_ManyEndedJobs_KeepsOnlyTheLatest()
    {
        var first = Guid.NewGuid();
        var firstJob = _registry.Start(_account, first, AiMessageTask.Summarize, AiLanguage.English, fresh: false);
        Source(first).Writer.TryComplete();
        await firstJob.Completion;
        for (var i = 0; i < AiJobRegistry.MaxEnded; i++)
        {
            var message = Guid.NewGuid();
            var job = _registry.Start(_account, message, AiMessageTask.Summarize, AiLanguage.English, fresh: false);
            Source(message).Writer.TryComplete();
            await job.Completion;
        }

        _registry.Start(_account, Guid.NewGuid(), AiMessageTask.Summarize, AiLanguage.English, fresh: false);

        _registry.Find(first).Should().BeNull("it is the oldest ended job");
    }

    /// <summary>
    /// Disposing the registry stops what runs.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Dispose_RunningJob_CancelsIt()
    {
        var job = _registry.Start(_account, Guid.NewGuid(), AiMessageTask.Summarize, AiLanguage.English, fresh: false);

        _registry.Dispose();
        await job.Completion;

        job.State.Should().Be(AiJobState.Stopped);
    }

    /// <summary>
    /// Gets the channel a message's request reads its answer from.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <returns>The channel.</returns>
    private Channel<AiOutput> Source(Guid message)
    {
        lock (_sources)
        {
            if (!_sources.TryGetValue(message, out var source))
            {
                source = Channel.CreateUnbounded<AiOutput>();
                _sources[message] = source;
            }

            return source;
        }
    }

    /// <summary>
    /// Waits until a condition holds.
    /// </summary>
    /// <param name="condition">The condition.</param>
    /// <returns>A task that completes when it holds.</returns>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        while (!condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(5), TestContext.Current.CancellationToken);
        }
    }
}
