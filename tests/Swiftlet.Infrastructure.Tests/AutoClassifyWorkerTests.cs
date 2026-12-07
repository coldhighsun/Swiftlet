using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Mediator;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Swiftlet.Application;
using Swiftlet.Application.Abstractions;
using Swiftlet.Application.Ai;
using Swiftlet.Application.Labels;
using Swiftlet.Application.Sync;
using Swiftlet.Domain.Labels;
using Swiftlet.Domain.Messages;
using Swiftlet.Infrastructure.Ai;
using ThrottledLogging;

namespace Swiftlet.Infrastructure.Tests;

/// <summary>
/// Tests the automatic classification of new mail and the command that applies classifications, with a real database
/// and a fake model.
/// </summary>
public sealed class AutoClassifyWorkerTests : IAsyncLifetime
{
    /// <summary>
    /// The database.
    /// </summary>
    private TestDatabase _database = null!;

    /// <summary>
    /// The services.
    /// </summary>
    private ServiceProvider _services = null!;

    /// <summary>
    /// The fake model, which is its own factory.
    /// </summary>
    private readonly FakeModel _model = new();

    /// <summary>
    /// The settings.
    /// </summary>
    private readonly DisabledAiSettings _settings = new();

    /// <summary>
    /// The clock.
    /// </summary>
    private readonly VirtualTimeProvider _time = new();

    /// <summary>
    /// The interface language the worker sees.
    /// </summary>
    private readonly FixedLanguage _language = new();

    /// <summary>
    /// The worker under test.
    /// </summary>
    private AutoClassifyWorker _worker = null!;

    /// <summary>
    /// The events the worker listens to.
    /// </summary>
    private SyncEvents _events = null!;

    /// <summary>
    /// The seeded account.
    /// </summary>
    private Guid _accountId;

    /// <summary>
    /// The seeded folder.
    /// </summary>
    private Guid _folderId;

    /// <summary>
    /// The first seeded message.
    /// </summary>
    private MailMessage _message = null!;

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        _database = await TestDatabase.CreateAsync(ct);
        var (account, folder) = await _database.SeedAccountAsync(ct);
        _accountId = account.Id;
        _folderId = folder.Id;
        _message = await AddMessageAsync(1);
        Configure(auto: true, create: true);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddSingleton<IAiSettings>(_settings);
        services.AddSingleton<IAiClientFactory>(_model);
        services.AddSingleton<ISecretStore>(new EmptySecrets());
        services.AddScoped<IMessageRepository>(_ => _database.CreateMessageRepository());
        services.AddScoped<ILabelRepository>(_ => _database.CreateLabelRepository());
        _services = services.BuildServiceProvider();
        _events = _services.GetRequiredService<SyncEvents>();
        _worker = new AutoClassifyWorker(
            _services.GetRequiredService<IServiceScopeFactory>(),
            _events,
            _settings,
            _language,
            _time,
            NullLogger<AutoClassifyWorker>.Instance);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _worker.Dispose();
        await _services.DisposeAsync();
        await _database.DisposeAsync();
    }

    /// <summary>
    /// With the switch off nothing is sent to the service, even when AI itself is ready.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ProcessAsync_AutoClassifyOff_SendsNothing()
    {
        Configure(auto: false, create: true);
        _model.Reply = _ => """{"newLabels":["Invoices"]}""";

        await _worker.ProcessAsync([Reference(_message)], TestContext.Current.CancellationToken);

        _model.Prompts.Should().BeEmpty();
        (await LabelNamesOfAsync(_message)).Should().BeEmpty();
    }

    /// <summary>
    /// Without a service for classifying nothing is sent, even with the switch on and other features set up.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ProcessAsync_NoServiceForClassification_SendsNothing()
    {
        _settings.SetAi(_settings.Ai.Without(AiFeature.Classification));
        _model.Reply = _ => """{"newLabels":["Invoices"]}""";

        await _worker.ProcessAsync([Reference(_message)], TestContext.Current.CancellationToken);

        _model.Prompts.Should().BeEmpty();
        (await LabelNamesOfAsync(_message)).Should().BeEmpty();
    }

    /// <summary>
    /// An existing label is applied at once, without asking.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ProcessAsync_ExistingLabel_IsApplied()
    {
        var ct = TestContext.Current.CancellationToken;
        var work = Label.Create("Work", "#E53935");
        await _database.CreateLabelRepository().AddAsync(work, ct);
        _model.Reply = _ => """{"labels":["Work"]}""";

        await _worker.ProcessAsync([Reference(_message)], ct);

        (await LabelNamesOfAsync(_message)).Should().Equal("Work");
    }

    /// <summary>
    /// A new label is created with a palette color when that is allowed, and attached.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ProcessAsync_NewLabelAllowed_CreatesAndAttaches()
    {
        var ct = TestContext.Current.CancellationToken;
        _model.Reply = _ => """{"labels":[],"newLabels":["Finance/Invoices"]}""";

        await _worker.ProcessAsync([Reference(_message)], ct);

        var labels = await _database.CreateLabelRepository().GetAllAsync(ct);
        labels.Should().ContainSingle().Which.Should().Match<Label>(l =>
            l.Name == "Finance/Invoices" && l.Color == LabelPalette.ColorAt(0));
        (await LabelNamesOfAsync(_message)).Should().Equal("Finance/Invoices");
    }

    /// <summary>
    /// With creating labels off, a new name is ignored while the rest of the suggestion is still applied.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ProcessAsync_NewLabelNotAllowed_IgnoresNameButAppliesExistingLabel()
    {
        var ct = TestContext.Current.CancellationToken;
        Configure(auto: true, create: false);
        await _database.CreateLabelRepository().AddAsync(Label.Create("Work", "#E53935"), ct);
        _model.Reply = _ => """{"labels":["Work"],"newLabels":["Invoices"]}""";

        await _worker.ProcessAsync([Reference(_message)], ct);

        (await _database.CreateLabelRepository().GetAllAsync(ct)).Should().ContainSingle().Which.Name.Should().Be("Work");
        (await LabelNamesOfAsync(_message)).Should().Equal("Work");
    }

    /// <summary>
    /// Two messages that get the same new label share one created label.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ProcessAsync_SameNewLabelForTwoMessages_CreatesItOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var second = await AddMessageAsync(2);
        _model.Reply = _ => """{"newLabels":["Invoices"]}""";

        await _worker.ProcessAsync([Reference(_message), Reference(second)], ct);

        (await _database.CreateLabelRepository().GetAllAsync(ct)).Should().ContainSingle();
        (await LabelNamesOfAsync(_message)).Should().Equal("Invoices");
        (await LabelNamesOfAsync(second)).Should().Equal("Invoices");
    }

    /// <summary>
    /// A message announced again is not sent to the service again.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ProcessAsync_SameMessageTwice_AsksOnce()
    {
        _model.Reply = _ => """{"newLabels":["Invoices"]}""";

        await _worker.ProcessAsync([Reference(_message)], TestContext.Current.CancellationToken);
        await _worker.ProcessAsync([Reference(_message)], TestContext.Current.CancellationToken);

        _model.Prompts.Should().ContainSingle();
    }

    /// <summary>
    /// The request carries the interface language, so label names are written in it.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ProcessAsync_ChineseInterface_AsksForChineseNames()
    {
        _language.CultureName = "zh-Hans";
        _model.Reply = _ => "{}";

        await _worker.ProcessAsync([Reference(_message)], TestContext.Current.CancellationToken);

        _model.Prompts.Single()[0].Text.Should().Contain("Write every new label name in Simplified Chinese");
    }

    /// <summary>
    /// A failure that concerns every message pauses the automatic classification for a while, then it resumes.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ProcessAsync_Unauthorized_PausesThenResumes()
    {
        var ct = TestContext.Current.CancellationToken;
        _model.Reply = _ => throw new AiException(AiFailure.Unauthorized);
        await _worker.ProcessAsync([Reference(_message)], ct);
        var second = await AddMessageAsync(2);
        _model.Reply = _ => """{"newLabels":["Invoices"]}""";

        await _worker.ProcessAsync([Reference(second)], ct);
        _model.Prompts.Should().ContainSingle("the service is left alone during the pause");

        _time.Advance(AutoClassifyWorker.PauseAfterFailure + TimeSpan.FromSeconds(1));
        await _worker.ProcessAsync([Reference(second)], ct);

        _model.Prompts.Should().HaveCount(2);
        (await LabelNamesOfAsync(second)).Should().Equal("Invoices");
    }

    /// <summary>
    /// One message that fails for itself does not stop the others.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ProcessAsync_OneMessageRejected_AppliesTheOthers()
    {
        var ct = TestContext.Current.CancellationToken;
        var second = await AddMessageAsync(2);
        _model.Reply = content => content.Contains("body-2", StringComparison.Ordinal)
            ? throw new AiException(AiFailure.Rejected)
            : """{"newLabels":["Invoices"]}""";

        await _worker.ProcessAsync([Reference(_message), Reference(second)], ct);

        (await LabelNamesOfAsync(_message)).Should().Equal("Invoices");
        (await LabelNamesOfAsync(second)).Should().BeEmpty();
    }

    /// <summary>
    /// The accounts that changed are announced, so the window shows the labels.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ProcessAsync_Applied_RaisesAccountSynced()
    {
        var announced = new List<(Guid Account, int NewMessages)>();
        _events.AccountSynced += (_, e) => announced.Add((e.AccountId, e.NewMessages));
        _model.Reply = _ => """{"newLabels":["Invoices"]}""";

        await _worker.ProcessAsync([Reference(_message)], TestContext.Current.CancellationToken);

        announced.Should().Equal((_accountId, 0));
    }

    /// <summary>
    /// A suggestion that changes nothing announces nothing.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ProcessAsync_NothingSuggested_RaisesNothing()
    {
        var announced = 0;
        _events.AccountSynced += (_, _) => announced++;
        _model.Reply = _ => """{"labels":[]}""";

        await _worker.ProcessAsync([Reference(_message)], TestContext.Current.CancellationToken);

        announced.Should().Be(0);
    }

    /// <summary>
    /// A message switched off while the service was answering is not changed.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ProcessAsync_SwitchedOffWhileAsking_AppliesNothing()
    {
        _model.Reply = _ =>
        {
            Configure(auto: false, create: true);
            return """{"newLabels":["Invoices"]}""";
        };

        await _worker.ProcessAsync([Reference(_message)], TestContext.Current.CancellationToken);

        (await LabelNamesOfAsync(_message)).Should().BeEmpty();
    }

    /// <summary>
    /// Once the service is taken away or the switch is turned off, the rest of a batch is not sent.
    /// </summary>
    /// <param name="removeService">Whether the service is taken away rather than the switch turned off.</param>
    /// <returns>A task that completes when the test finished.</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProcessAsync_SettingsChangedDuringBatch_SendsNoFurtherMessage(bool removeService)
    {
        var second = await AddMessageAsync(2);
        var third = await AddMessageAsync(3);
        _model.Reply = _ =>
        {
            if (removeService)
            {
                _settings.SetAi(_settings.Ai.Without(AiFeature.Classification));
            }
            else
            {
                Configure(auto: false, create: true);
            }

            return "{}";
        };

        await _worker.ProcessAsync(
            [Reference(_message), Reference(second), Reference(third)], TestContext.Current.CancellationToken);

        _model.Prompts.Should().ContainSingle();

        // No pause: with a service again the next announcement is asked about at once.
        Configure(auto: true, create: true);
        _model.Reply = _ => "{}";
        await _worker.ProcessAsync([Reference(third)], TestContext.Current.CancellationToken);
        _model.Prompts.Should().HaveCount(2);
    }

    /// <summary>
    /// New mail reaches the service only after a short wait for the rest of its group, and only when the switch is on.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ExecuteAsync_NewMailAnnounced_ClassifiesAfterTheGatherDelay()
    {
        var ct = TestContext.Current.CancellationToken;
        _model.Reply = _ => """{"newLabels":["Invoices"]}""";
        var applied = 0;
        _events.AccountSynced += (_, _) => Interlocked.Increment(ref applied);
        await _worker.StartAsync(ct);
        try
        {
            // The worker listens from StartAsync on, so the announcements below cannot be missed.
            Configure(auto: false, create: true);
            _events.RaiseNewMailArrived(Announce(_message));
            Configure(auto: true, create: true);
            _events.RaiseNewMailArrived(Announce(_message));
            await WatcherHarness.WaitUntilAsync(() => _time.PendingTimerCount == 1, ct);
            _model.Prompts.Should().BeEmpty("the group is still being gathered");

            _time.Advance(AutoClassifyWorker.GatherDelay);

            // The announcement comes after the result was stored; reading earlier would share the test database
            // context with the worker's writes.
            await WatcherHarness.WaitUntilAsync(() => Volatile.Read(ref applied) == 1, ct);
            (await LabelNamesOfAsync(_message)).Should().Equal("Invoices");
        }
        finally
        {
            await _worker.StopAsync(CancellationToken.None);
        }

        _model.Prompts.Should().ContainSingle("the announcement made while the switch was off was ignored");
    }

    /// <summary>
    /// A message whose own request failed is asked about again when it is announced again.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ProcessAsync_RequestFailedForTheMessage_IsAskedAgainWhenAnnouncedAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        _model.Reply = _ => throw new AiException(AiFailure.Unavailable);
        await _worker.ProcessAsync([Reference(_message)], ct);
        _model.Reply = _ => """{"newLabels":["Invoices"]}""";

        await _worker.ProcessAsync([Reference(_message)], ct);

        _model.Prompts.Should().HaveCount(2);
        (await LabelNamesOfAsync(_message)).Should().Equal("Invoices");
    }

    /// <summary>
    /// Mail that arrives during the pause after a general failure waits in the queue and is classified afterwards, together
    /// with the message that had no answer.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ExecuteAsync_ArrivalDuringPause_IsClassifiedAfterwards()
    {
        var ct = TestContext.Current.CancellationToken;
        var applied = 0;
        _events.AccountSynced += (_, _) => Interlocked.Increment(ref applied);
        _model.Reply = _ => throw new AiException(AiFailure.Unauthorized);
        await _worker.StartAsync(ct);
        try
        {
            _events.RaiseNewMailArrived(Announce(_message));
            await WatcherHarness.WaitUntilAsync(() => _time.PendingTimerCount == 1, ct);
            _time.Advance(AutoClassifyWorker.GatherDelay);
            await WatcherHarness.WaitUntilAsync(() => _model.Prompts.Count == 1, ct);

            // The loop now waits for the end of the pause; the failed message is back in the queue.
            await WatcherHarness.WaitUntilAsync(() => _time.PendingTimerCount == 1, ct);
            var second = await AddMessageAsync(2);
            _events.RaiseNewMailArrived(Announce(second));
            _model.Reply = _ => """{"newLabels":["Invoices"]}""";
            _model.Prompts.Should().ContainSingle("nothing is asked during the pause");

            _time.Advance(AutoClassifyWorker.PauseAfterFailure);
            await WatcherHarness.WaitUntilAsync(() => _time.PendingTimerCount == 1, ct);
            _time.Advance(AutoClassifyWorker.GatherDelay);
            await WatcherHarness.WaitUntilAsync(() => Volatile.Read(ref applied) == 1, ct);

            _model.Prompts.Should().HaveCount(3);
            (await LabelNamesOfAsync(_message)).Should().Equal("Invoices");
            (await LabelNamesOfAsync(second)).Should().Equal("Invoices");
        }
        finally
        {
            await _worker.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// Mail can only make the model propose so many labels per hour; further names are ignored until the hour has passed,
    /// while labels that exist are still attached.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ProcessAsync_ManyNewLabels_StaysWithinTheHourlyBudget()
    {
        var ct = TestContext.Current.CancellationToken;
        _model.Reply = _ => $$"""{"newLabels":["L{{Guid.NewGuid():N}}"]}""";
        List<MessageReference> first = [];
        for (uint uid = 2; uid < 14; uid++)
        {
            first.Add(Reference(await AddMessageAsync(uid)));
        }

        await _worker.ProcessAsync(first, ct);
        (await _database.CreateLabelRepository().GetAllAsync(ct)).Should().HaveCount(AutoClassifyWorker.MaxNewLabelsPerWindow);

        await _worker.ProcessAsync([Reference(await AddMessageAsync(14))], ct);
        (await _database.CreateLabelRepository().GetAllAsync(ct)).Should().HaveCount(
            AutoClassifyWorker.MaxNewLabelsPerWindow, "the budget of the hour is used up");

        _time.Advance(AutoClassifyWorker.LabelBudgetWindow + TimeSpan.FromSeconds(1));
        await _worker.ProcessAsync([Reference(await AddMessageAsync(15))], ct);
        (await _database.CreateLabelRepository().GetAllAsync(ct)).Should().HaveCount(
            AutoClassifyWorker.MaxNewLabelsPerWindow + 1);
    }

    /// <summary>
    /// A flood of announcements fills the queue and is reported once, not once per message.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task OnNewMailArrived_QueueFull_WarnsOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var log = new CapturingLogger();
        log.ResetThrottle(AutoClassifyWorker.OverflowLogKey);
        using var worker = new AutoClassifyWorker(
            _services.GetRequiredService<IServiceScopeFactory>(), _events, _settings, _language, _time, log);
        await worker.StartAsync(ct);
        try
        {
            for (var i = 0; i < AutoClassifyWorker.QueueCapacity + 50; i++)
            {
                var summary = new NewMailSummary("A", "a@example.com", "s", DateTimeOffset.UtcNow, Guid.NewGuid(), _folderId, "p");
                _events.RaiseNewMailArrived(new NewMailEventArgs(_accountId, "me@example.com", [summary]));
            }
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }

        log.Warnings.Should().ContainSingle(w => w.Contains("behind", StringComparison.Ordinal));
        _model.Prompts.Should().BeEmpty();
    }

    /// <summary>
    /// Applying creates a label once, attaches existing and new labels, and skips a message that is gone.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Apply_Changes_ReportsWhatHappened()
    {
        var ct = TestContext.Current.CancellationToken;
        var work = Label.Create("Work", "#E53935");
        await _database.CreateLabelRepository().AddAsync(work, ct);
        var second = await AddMessageAsync(2);
        var changes = new List<ClassificationChange>
        {
            new(_accountId, _message.Id, [work.Id], ["Invoices"]),
            new(_accountId, second.Id, [], [" invoices "]),
            new(_accountId, Guid.NewGuid(), [work.Id], []),
        };

        await using var scope = _services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<ISender>()
            .Send(new ApplyClassificationCommand(changes, AllowCreateLabels: true), ct);

        (result.MessagesChanged, result.LabelsCreated, result.MessagesSkipped).Should().Be((2, 1, 1));
        result.AccountIds.Should().Equal(_accountId);
        (await LabelNamesOfAsync(_message)).Should().BeEquivalentTo("Work", "Invoices");
        (await LabelNamesOfAsync(second)).Should().Equal("Invoices");
    }

    /// <summary>
    /// A preset status label is created with its own color, any other new label with one from the palette.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Apply_StatusLabelName_CreatesItWithItsFixedColor()
    {
        var ct = TestContext.Current.CancellationToken;
        var changes = new List<ClassificationChange> { new(_accountId, _message.Id, [], ["需要回复", "Invoices"]) };

        await using var scope = _services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ISender>()
            .Send(new ApplyClassificationCommand(changes, AllowCreateLabels: true), ct);

        var created = await _database.CreateLabelRepository().GetAllAsync(ct);
        created.Single(l => l.Name == "需要回复").Color.Should().Be("#1E88E5");
        created.Single(l => l.Name == "Invoices").Color.Should().Be(LabelPalette.ColorAt(1));
    }

    /// <summary>
    /// A name of an existing label is attached even when creating labels is not allowed, spelling of the levels aside.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Apply_NameOfExistingLabelWithoutCreating_AttachesIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await _database.CreateLabelRepository().AddAsync(Label.Create("Finance/Invoices", "#E53935"), ct);
        var changes = new List<ClassificationChange> { new(_accountId, _message.Id, [], ["finance / invoices", "Other"]) };

        await using var scope = _services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<ISender>()
            .Send(new ApplyClassificationCommand(changes, AllowCreateLabels: false), ct);

        result.LabelsCreated.Should().Be(0);
        (await LabelNamesOfAsync(_message)).Should().Equal("Finance/Invoices");
        (await _database.CreateLabelRepository().GetAllAsync(ct)).Should().ContainSingle();
    }

    /// <summary>
    /// The limit on new labels stops creation, while existing labels are still attached.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Apply_MaxNewLabels_StopsCreatingButStillAttachesExistingOnes()
    {
        var ct = TestContext.Current.CancellationToken;
        var work = Label.Create("Work", "#E53935");
        await _database.CreateLabelRepository().AddAsync(work, ct);
        var changes = new List<ClassificationChange> { new(_accountId, _message.Id, [work.Id], ["First", "Second"]) };

        await using var scope = _services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<ISender>()
            .Send(new ApplyClassificationCommand(changes, AllowCreateLabels: true, MaxNewLabels: 1), ct);

        result.LabelsCreated.Should().Be(1);
        (await LabelNamesOfAsync(_message)).Should().BeEquivalentTo("Work", "First");
        (await _database.CreateLabelRepository().GetAllAsync(ct)).Should().HaveCount(2);
    }

    /// <summary>
    /// A limit of zero creates nothing.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Apply_NoBudget_CreatesNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var changes = new List<ClassificationChange> { new(_accountId, _message.Id, [], ["First"]) };

        await using var scope = _services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<ISender>()
            .Send(new ApplyClassificationCommand(changes, AllowCreateLabels: true, MaxNewLabels: 0), ct);

        result.LabelsCreated.Should().Be(0);
        (await _database.CreateLabelRepository().GetAllAsync(ct)).Should().BeEmpty();
        (await LabelNamesOfAsync(_message)).Should().BeEmpty();
    }

    /// <summary>
    /// A name too long for a label is skipped without failing the command.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Apply_NameTooLong_IsIgnored()
    {
        var ct = TestContext.Current.CancellationToken;
        var changes = new List<ClassificationChange>
        {
            new(_accountId, _message.Id, [], [new string('x', Label.MaxNameLength + 1)]),
        };

        await using var scope = _services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<ISender>()
            .Send(new ApplyClassificationCommand(changes, AllowCreateLabels: true), ct);

        (result.MessagesChanged, result.LabelsCreated, result.MessagesSkipped).Should().Be((0, 0, 0));
        (await LabelNamesOfAsync(_message)).Should().BeEmpty();
    }

    /// <summary>
    /// Creates a reference to a message.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <returns>The reference.</returns>
    private static MessageReference Reference(MailMessage message)
    {
        return new MessageReference(message.AccountId, message.Id);
    }

    /// <summary>
    /// Builds the announcement of a message.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <returns>The event data.</returns>
    private static NewMailEventArgs Announce(MailMessage message)
    {
        var summary = new NewMailSummary("A", "a@example.com", "s", DateTimeOffset.UtcNow, message.Id, message.FolderId, "p");
        return new NewMailEventArgs(message.AccountId, "me@example.com", [summary]);
    }

    /// <summary>
    /// Sets the AI settings: ready, with the automatic classification as given.
    /// </summary>
    /// <param name="auto">Whether new mail is classified automatically.</param>
    /// <param name="create">Whether labels may be created.</param>
    private void Configure(bool auto, bool create)
    {
        _settings.SetAi(AiTestSettings.Ready() with
        {
            AutoClassifyNewMail = auto,
            AutoCreateLabels = create,
        });
    }

    /// <summary>
    /// Adds a message to the seeded folder; its body is <c>body-{uid}</c>.
    /// </summary>
    /// <param name="uid">The UID.</param>
    /// <returns>The message.</returns>
    private async Task<MailMessage> AddMessageAsync(uint uid)
    {
        var message = MailMessage.Create(
            _accountId, _folderId, uid, "s", "A", "a@example.com", "r", DateTimeOffset.UtcNow, $"body-{uid}");
        await _database.CreateMessageRepository().AddAsync(message, TestContext.Current.CancellationToken);
        return message;
    }

    /// <summary>
    /// Reads the stored label names of a message.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <returns>The names.</returns>
    private async Task<List<string>> LabelNamesOfAsync(MailMessage message)
    {
        var stored = await _database.CreateMessageRepository()
            .GetAsync(message.AccountId, message.Id, TestContext.Current.CancellationToken);
        return [.. stored!.Labels.Select(l => l.Name)];
    }

    /// <summary>
    /// A logger that keeps the warnings.
    /// </summary>
    private sealed class CapturingLogger : ILogger<AutoClassifyWorker>
    {
        /// <summary>
        /// Gets the texts of the warnings.
        /// </summary>
        public List<string> Warnings { get; } = [];

        /// <inheritdoc />
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        /// <inheritdoc />
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                lock (Warnings)
                {
                    Warnings.Add(formatter(state, exception));
                }
            }
        }
    }

    /// <summary>
    /// An interface language set by the test.
    /// </summary>
    private sealed class FixedLanguage : IUiLanguage
    {
        /// <inheritdoc />
        public string CultureName { get; set; } = "en";
    }

    /// <summary>
    /// A model answering with a function of the sent content.
    /// </summary>
    private sealed class FakeModel : IAiClientFactory, IChatClient
    {
        /// <summary>
        /// Gets or sets the function that answers by the sent content.
        /// </summary>
        public Func<string, string> Reply { get; set; } = _ => "{}";

        /// <summary>
        /// Gets the conversations received.
        /// </summary>
        public List<List<ChatMessage>> Prompts { get; } = [];

        /// <inheritdoc />
        public IChatClient Create(AiConnection connection)
        {
            return this;
        }

        /// <inheritdoc />
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            List<ChatMessage> prompt = [.. messages];
            lock (Prompts)
            {
                Prompts.Add(prompt);
            }

            var answer = Reply(prompt[1].Text);
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, answer);
            yield return new ChatResponseUpdate { FinishReason = ChatFinishReason.Stop };
        }

        /// <inheritdoc />
        public object? GetService(Type serviceType, object? serviceKey = null)
        {
            return null;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            // Nothing is held.
        }
    }

    /// <summary>
    /// A secret store without secrets.
    /// </summary>
    private sealed class EmptySecrets : ISecretStore
    {
        /// <inheritdoc />
        public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<string?>(null);
        }

        /// <inheritdoc />
        public Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
    }
}
