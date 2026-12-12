using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Mediator;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Swiftlet.Application;
using Swiftlet.Application.Abstractions;
using Swiftlet.Application.Ai;
using Swiftlet.Application.Messages;
using Swiftlet.Domain.Labels;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Infrastructure.Tests;

/// <summary>
/// Tests the summary and translation requests through the real Mediator pipeline, a real database and a fake model.
/// </summary>
public sealed class AiMessageRequestTests : IAsyncLifetime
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
    /// Everything logged.
    /// </summary>
    private readonly CapturingLoggerProvider _log = new();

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
            account.Id, folder.Id, 1, "private-subject", "A", "a@example.com", "r", DateTimeOffset.UtcNow, "private-body");
        await _database.CreateMessageRepository().AddAsync(_message, ct);

        _settings.SetAi(AiTestSettings.Ready());
        _services = BuildServices();
    }

    /// <summary>
    /// Builds the services; a second set has an empty memory of answers, like a restarted application.
    /// </summary>
    /// <returns>The services.</returns>
    private ServiceProvider BuildServices()
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(_log));
        services.AddApplication();
        services.AddSingleton<IAiSettings>(_settings);
        services.AddSingleton<IAiClientFactory>(_model);
        services.AddSingleton<ISecretStore>(new EmptySecrets());
        services.AddScoped<IMessageRepository>(_ => _database.CreateMessageRepository());
        services.AddScoped<ILabelRepository>(_ => _database.CreateLabelRepository());
        services.AddScoped<IAiResultStore>(_ => _database.CreateAiResultStore());
        return services.BuildServiceProvider();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await _database.DisposeAsync();
    }

    /// <summary>
    /// The answer streams through, the mail is sent between delimiters and the log holds neither mail nor answer.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Summarize_Ready_StreamsTheAnswerWithoutLoggingContent()
    {
        _model.Pieces = ["<think>hidden</think>", "private-", "answer"];

        var parts = await SummarizeAsync();

        parts.Should().Equal(new AiOutput(AiOutputKind.Text, "private-"), new AiOutput(AiOutputKind.Text, "answer"));
        var prompt = _model.Prompts.Should().ContainSingle().Subject;
        prompt[0].Role.Should().Be(ChatRole.System);
        prompt[1].Text.Should().Contain("private-body").And.Contain("private-subject");
        _model.Options.Should().ContainSingle().Which!.MaxOutputTokens.Should().Be(16_000);
        _model.Options[0]!.Tools.Should().BeNull();
        _log.Messages.Should().Contain(m => m.Contains("SummarizeMessageQuery", StringComparison.Ordinal))
            .And.NotContain(m => m.Contains("private-", StringComparison.Ordinal));
    }

    /// <summary>
    /// A second request is answered from memory; asking for a fresh one calls the model again.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Summarize_Repeated_UsesTheKeptAnswerUnlessFresh()
    {
        _model.Pieces = ["a", "b"];
        await SummarizeAsync();

        var kept = await SummarizeAsync();
        await SummarizeAsync(fresh: true);

        kept.Should().Equal(new AiOutput(AiOutputKind.Text, "ab"));
        _model.Prompts.Should().HaveCount(2);
    }

    /// <summary>
    /// Nothing is sent while AI is off.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_NotReady_ThrowsWithoutSending()
    {
        // The other features keep their service: only translation has none.
        _settings.SetAi(_settings.Ai.Without(AiFeature.Translation));

        var act = async () =>
        {
            await using var scope = _services.CreateAsyncScope();
            var query = new TranslateMessageQuery(_message.AccountId, _message.Id, AiLanguage.English);
            await foreach (var _ in scope.ServiceProvider.GetRequiredService<ISender>()
                .CreateStream(query, TestContext.Current.CancellationToken))
            {
                // Only the failure matters.
            }
        };

        (await act.Should().ThrowAsync<AiException>()).Which.Failure.Should().Be(AiFailure.NotConfigured);
        _model.Prompts.Should().BeEmpty();
    }

    /// <summary>
    /// A long body is reported as cut, and an answer ending at the length limit too; the cached answer says both again.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Summarize_Truncated_ReportsBothEnds()
    {
        _settings.SetAi(_settings.Ai.WithService(p => p with { MaxInputCharacters = 3 }));
        _model.Pieces = ["a"];
        _model.Finish = ChatFinishReason.Length;
        AiOutputKind[] expected = [AiOutputKind.InputTruncated, AiOutputKind.Text, AiOutputKind.OutputTruncated];

        var first = await SummarizeAsync();
        var second = await SummarizeAsync();

        first.Select(p => p.Kind).Should().Equal(expected);
        second.Select(p => p.Kind).Should().Equal(expected);
    }

    /// <summary>
    /// A refusal is reported and not kept.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Summarize_Refused_ReportsItAndKeepsNothing()
    {
        _model.Pieces = ["partial"];
        _model.Finish = ChatFinishReason.ContentFilter;

        var parts = await SummarizeAsync();
        await SummarizeAsync();

        parts[^1].Kind.Should().Be(AiOutputKind.Refused);
        _model.Prompts.Should().HaveCount(2);
    }

    /// <summary>
    /// Compatible services get no output limit, because many reject a large one.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Summarize_CompatibleService_SetsNoOutputLimit()
    {
        _settings.SetAi(_settings.Ai.WithService(p => p with
        {
            Provider = AiProvider.OpenAiCompatible,
            Endpoint = "http://localhost:11434/v1",
            ConfirmedDestination = "OpenAiCompatible|http://localhost:11434",
        }));
        _model.Pieces = ["a"];

        await SummarizeAsync();

        _model.Options.Should().ContainSingle().Which!.MaxOutputTokens.Should().BeNull();
    }

    /// <summary>
    /// A rewrite sends only the given text between delimiters, and nothing of it is logged.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Rewrite_Text_SendsItDelimitedWithoutLoggingIt()
    {
        _model.Pieces = ["private-answer"];

        var parts = await StreamAsync(new RewriteTextQuery("private-draft", AiWritingAction.Formal));

        parts.Should().Equal(new AiOutput(AiOutputKind.Text, "private-answer"));
        var prompt = _model.Prompts.Should().ContainSingle().Subject;
        prompt[0].Text.Should().Contain("formal");
        prompt[1].Text.Should().StartWith("<draft-").And.Contain("private-draft").And.NotContain("private-body");
        _log.Messages.Should().Contain(m => m.Contains("RewriteTextQuery", StringComparison.Ordinal))
            .And.NotContain(m => m.Contains("private-", StringComparison.Ordinal));
    }

    /// <summary>
    /// A draft sends the replied message and the notes, each in its own delimiters.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task DraftReply_Notes_SendsMailAndNotesWithoutLoggingThem()
    {
        _model.Pieces = ["private-answer"];

        await StreamAsync(new DraftReplyQuery(_message.AccountId, _message.Id, "private-notes"));

        var content = _model.Prompts.Should().ContainSingle().Subject[1].Text;
        content.Should().StartWith("<email-").And.Contain("private-body").And.Contain("<notes-").And.Contain("private-notes");
        _log.Messages.Should().NotContain(m => m.Contains("private-", StringComparison.Ordinal));
    }

    /// <summary>
    /// A text of the user above the limit is refused instead of being cut, because the answer would replace it.
    /// </summary>
    /// <param name="draft">Whether a reply is drafted rather than a text rewritten.</param>
    /// <returns>A task that completes when the test finished.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Writing_TextAboveTheLimit_SendsNothing(bool draft)
    {
        _settings.SetAi(_settings.Ai.WithService(p => p with { MaxInputCharacters = 3 }));
        IStreamQuery<AiOutput> query = draft
            ? new DraftReplyQuery(_message.AccountId, _message.Id, "long notes")
            : new RewriteTextQuery("long text", AiWritingAction.Polish);

        var act = () => StreamAsync(query);

        (await act.Should().ThrowAsync<AiException>()).Which.Failure.Should().Be(AiFailure.TooLong);
        _model.Prompts.Should().BeEmpty();
    }

    /// <summary>
    /// Writing help sends nothing while AI is off.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Rewrite_NotReady_SendsNothing()
    {
        _settings.SetAi(_settings.Ai.Without(AiFeature.Writing));

        var act = () => StreamAsync(new RewriteTextQuery("text", AiWritingAction.Polish));

        (await act.Should().ThrowAsync<AiException>()).Which.Failure.Should().Be(AiFailure.NotConfigured);
        _model.Prompts.Should().BeEmpty();
    }

    /// <summary>
    /// Every feature asks the service assigned to it, not another one.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Features_DifferentServices_EachUsesItsOwn()
    {
        var first = AiTestSettings.Ready();
        var other = first.Profiles[0] with { Id = Guid.NewGuid(), Name = "Other", Model = "other-model" };
        _settings.SetAi(first with
        {
            Profiles = [first.Profiles[0], other],
            Assignments = first.Assignments with { Writing = other.Id },
        });
        _model.Pieces = ["answer"];

        await SummarizeAsync();
        await StreamAsync(new RewriteTextQuery("text", AiWritingAction.Polish));

        _model.Connections.Select(c => c.Model).Should().Equal(AiModels.DefaultClaudeModel, "other-model");
    }

    /// <summary>
    /// Each message is asked about on its own with the label names, and only changes are suggested.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Classify_Messages_SuggestsOnlyChangesOnePerRequest()
    {
        var ct = TestContext.Current.CancellationToken;
        var work = Label.Create("private-work", "#E53935");
        var home = Label.Create("private-home", "#1E88E5");
        await _database.CreateLabelRepository().AddAsync(work, ct);
        await _database.CreateLabelRepository().AddAsync(home, ct);
        var second = await AddMessageAsync(2, "second-body");
        second.AddLabel(work);
        await _database.CreateMessageRepository().SaveLabelsAsync(second, ct);
        _model.Reply = _ => """{"labels":["private-work"]}""";

        var results = await ClassifyAsync(Reference(_message), Reference(second), new(_message.AccountId, Guid.NewGuid()));

        results.Should().HaveCount(3);
        results.Single(r => r.Message == Reference(_message)).Should().Match<MessageClassification>(r =>
            r.Status == ClassificationStatus.Suggested && r.LabelIds.Single() == work.Id);
        results.Where(r => r.Message != Reference(_message))
            .Should().OnlyContain(r => r.Status == ClassificationStatus.NoSuggestion);
        _model.Prompts.Should().HaveCount(2).And.OnlyContain(prompt =>
            prompt[0].Text.Contains("private-home")
            && prompt[1].Text.Contains("private-body") != prompt[1].Text.Contains("second-body"));
        _log.Messages.Should().NotContain(m => m.Contains("private-", StringComparison.Ordinal));
        (await _database.CreateMessageRepository().GetAsync(_message.AccountId, _message.Id, ct))!
            .Labels.Should().BeEmpty("nothing is applied by classifying");
    }

    /// <summary>
    /// A label that does not exist is only suggested by name: it makes the message a suggestion and nothing is created.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Classify_NewLabelProposed_SuggestsNameWithoutCreatingIt()
    {
        var ct = TestContext.Current.CancellationToken;
        _model.Reply = _ => """{"labels":[],"newLabels":["Invoices"]}""";

        var results = await ClassifyAsync(Reference(_message));

        results.Should().ContainSingle().Which.Should().Match<MessageClassification>(r =>
            r.Status == ClassificationStatus.Suggested && r.LabelIds.Count == 0);
        results[0].NewLabelNames.Should().Equal("Invoices");
        (await _database.CreateLabelRepository().GetAllAsync(ct)).Should().BeEmpty("nothing is created by classifying");
        _model.Prompts.Single()[0].Text.Should().Contain("newLabels");
    }

    /// <summary>
    /// The instructions ask for new label names in the language of the interface.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Classify_TraditionalChinese_AsksForNamesInThatLanguage()
    {
        _model.Reply = _ => """{"labels":[]}""";

        await ClassifyAsync(AiLanguage.TraditionalChinese, Reference(_message));

        _model.Prompts.Single()[0].Text.Should().Contain("Write every new label name in Traditional Chinese");
    }

    /// <summary>
    /// At most two requests run at once and at most twenty messages are classified.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Classify_ManyMessages_LimitsCountAndConcurrency()
    {
        _model.Reply = _ => """{"labels":[]}""";

        var results = await ClassifyAsync([.. Enumerable.Repeat(Reference(_message), 25)]);

        results.Should().HaveCount(ClassifyMessagesQuery.MaxMessages)
            .And.OnlyContain(r => r.Status == ClassificationStatus.NoSuggestion);
        _model.MostAtOnce.Should().Be(2);
    }

    /// <summary>
    /// Each result belongs to the message whose mail produced the answer (the model here answers by what it receives),
    /// and no request carries another message's text.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Classify_SeveralMessages_EachRequestHoldsOnlyItsOwnMail()
    {
        var github = await AddMessageAsync(2, "github-body");
        var bank = await AddMessageAsync(3, "bank-body");
        _model.Reply = content => content.Contains("bank-body", StringComparison.Ordinal)
            ? """{"newLabels":["Payments"]}"""
            : """{"labels":[]}""";

        var results = await ClassifyAsync(Reference(github), Reference(bank), Reference(_message));

        _model.Prompts.Should().HaveCount(3);
        string[] bodies = ["github-body", "bank-body", "private-body"];
        foreach (var body in bodies)
        {
            var others = bodies.Where(b => b != body).ToList();
            _model.Prompts.Where(p => p[1].Text.Contains(body, StringComparison.Ordinal)).Should().ContainSingle()
                .Which[1].Text.Should().NotContainAny(others);
        }

        results.Single(r => r.Message == Reference(bank)).NewLabelNames.Should().Equal("Payments");
        results.Single(r => r.Message == Reference(github)).Status.Should().Be(ClassificationStatus.NoSuggestion);
        results.Single(r => r.Message == Reference(_message)).Status.Should().Be(ClassificationStatus.NoSuggestion);
    }

    /// <summary>
    /// The automatic classification asks one message after the other, tells the model to answer nothing when unsure and
    /// keeps the code hosting counter-example.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Classify_Automatic_RunsOneRequestAtATimeAndAsksForCaution()
    {
        _settings.SetAi(AiTestSettings.Ready() with { AutoClassifyNewMail = true });
        _model.Reply = _ => """{"labels":[]}""";

        await using var scope = _services.CreateAsyncScope();
        var query = new ClassifyMessagesQuery([.. Enumerable.Repeat(Reference(_message), 6)], IsAutomatic: true);
        await foreach (var unused in scope.ServiceProvider.GetRequiredService<ISender>()
            .CreateStream(query, TestContext.Current.CancellationToken))
        {
            _ = unused;
        }

        _model.MostAtOnce.Should().Be(1);
        _model.Prompts.Should().OnlyContain(p => p[0].Text.Contains("a wrong label is worse than none", StringComparison.Ordinal)
            && p[0].Text.Contains("code hosting", StringComparison.Ordinal));
    }

    /// <summary>
    /// The question of a user does not carry the automatic caution, keeps the code hosting counter-example and has no
    /// empty line where the caution would be.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Classify_Manual_DoesNotCarryTheAutomaticCaution()
    {
        _model.Reply = _ => """{"labels":[]}""";

        await ClassifyAsync(Reference(_message));

        var instructions = _model.Prompts.Single()[0].Text;
        instructions.Should().NotContain("a wrong label is worse than none")
            .And.Contain("code hosting")
            .And.NotContain("\n\n");
    }

    /// <summary>
    /// A failure that may concern one message is reported for it and the others go on.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Classify_OneRejected_ContinuesWithTheOthers()
    {
        var second = await AddMessageAsync(2, "second-body");
        _model.Reply = content => content.Contains("second-body", StringComparison.Ordinal)
            ? throw new AiException(AiFailure.Rejected, 400) { Detail = "context too small" }
            : """{"newLabels":["Invoices"]}""";

        var results = await ClassifyAsync(Reference(_message), Reference(second));

        results.Single(r => r.Message == Reference(second)).Should().Match<MessageClassification>(r =>
            r.Status == ClassificationStatus.Failed && r.Failure == AiFailure.Rejected
            && r.FailureStatus == 400 && r.FailureDetail == "context too small");
        results.Single(r => r.Message == Reference(_message)).Status.Should().Be(ClassificationStatus.Suggested);
    }

    /// <summary>
    /// A failure that concerns every message ends the request.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Classify_Unauthorized_Stops()
    {
        _model.Reply = _ => throw new AiException(AiFailure.Unauthorized);

        var act = () => ClassifyAsync([.. Enumerable.Repeat(Reference(_message), 10)]);

        (await act.Should().ThrowAsync<AiException>()).Which.Failure.Should().Be(AiFailure.Unauthorized);
        _model.Prompts.Count.Should().BeLessThanOrEqualTo(2, "only the requests already running are sent");
    }

    /// <summary>
    /// Gets the reference of a message.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <returns>The reference.</returns>
    private static MessageReference Reference(MailMessage message)
    {
        return new MessageReference(message.AccountId, message.Id);
    }

    /// <summary>
    /// Adds another message to the seeded folder.
    /// </summary>
    /// <param name="uid">The UID.</param>
    /// <param name="body">The body.</param>
    /// <returns>The message.</returns>
    private async Task<MailMessage> AddMessageAsync(uint uid, string body)
    {
        var message = MailMessage.Create(
            _message.AccountId, _message.FolderId, uid, "s", "A", "a@example.com", "r", DateTimeOffset.UtcNow, body);
        await _database.CreateMessageRepository().AddAsync(message, TestContext.Current.CancellationToken);
        return message;
    }

    /// <summary>
    /// Runs a classification.
    /// </summary>
    /// <param name="references">The messages.</param>
    /// <returns>The results.</returns>
    private Task<List<MessageClassification>> ClassifyAsync(params MessageReference[] references)
    {
        return ClassifyAsync(AiLanguage.English, references);
    }

    /// <summary>
    /// Runs a classification for an interface language.
    /// </summary>
    /// <param name="language">The language new label names are written in.</param>
    /// <param name="references">The messages.</param>
    /// <returns>The results.</returns>
    private async Task<List<MessageClassification>> ClassifyAsync(AiLanguage language, params MessageReference[] references)
    {
        await using var scope = _services.CreateAsyncScope();
        var results = new List<MessageClassification>();
        await foreach (var result in scope.ServiceProvider.GetRequiredService<ISender>()
            .CreateStream(new ClassifyMessagesQuery(references, language), TestContext.Current.CancellationToken))
        {
            results.Add(result);
        }

        return results;
    }

    /// <summary>
    /// Runs a streamed request through Mediator.
    /// </summary>
    /// <param name="query">The request.</param>
    /// <returns>The parts of the answer.</returns>
    private async Task<List<AiOutput>> StreamAsync(IStreamQuery<AiOutput> query)
    {
        await using var scope = _services.CreateAsyncScope();
        var parts = new List<AiOutput>();
        await foreach (var part in scope.ServiceProvider.GetRequiredService<ISender>()
            .CreateStream(query, TestContext.Current.CancellationToken))
        {
            parts.Add(part);
        }

        return parts;
    }

    /// <summary>
    /// Runs a summary request.
    /// </summary>
    /// <param name="fresh">Whether to ignore the kept answer.</param>
    /// <returns>The parts of the answer.</returns>
    private Task<List<AiOutput>> SummarizeAsync(bool fresh = false)
    {
        return SummarizeAsync(_services, fresh);
    }

    /// <summary>
    /// Summarizes the seeded message through other services.
    /// </summary>
    /// <param name="services">The services.</param>
    /// <param name="fresh">Whether to ignore the kept answer.</param>
    /// <returns>The parts of the answer.</returns>
    private async Task<List<AiOutput>> SummarizeAsync(IServiceProvider services, bool fresh = false)
    {
        await using var scope = services.CreateAsyncScope();
        var query = new SummarizeMessageQuery(_message.AccountId, _message.Id, AiLanguage.English, fresh);
        var parts = new List<AiOutput>();
        await foreach (var part in scope.ServiceProvider.GetRequiredService<ISender>()
            .CreateStream(query, TestContext.Current.CancellationToken))
        {
            parts.Add(part);
        }

        return parts;
    }

    /// <summary>
    /// An HTML message is translated piece by piece: the model sees the text and markers only, and the layout, the
    /// attributes and the scripts of the message come back untouched.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_HtmlMessage_TranslatesPiecesAndKeepsTheLayout()
    {
        var id = await AddHtmlMessageAsync();
        _model.Reply = content => MapPieces(content, Translate);

        var parts = await TranslateAsync(id);

        var html = parts.Single(p => p.Kind == AiOutputKind.Html).Text;
        html.Should().Contain("<table>").And.Contain("你好 <b class=\"x\">世界</b>").And.Contain("<p>再见</p>")
            .And.Contain("<script>alert(1)</script>");
        parts.Should().Contain(p => p.Kind == AiOutputKind.Text && p.Text.Contains("你好 世界", StringComparison.Ordinal));
        parts.Should().Contain(new AiOutput(AiOutputKind.Progress, Done: 2, Total: 2));
        var sent = _model.Prompts.Should().ContainSingle().Subject[1].Text;
        sent.Should().Contain("<x1>world</x1>").And.NotContain("alert").And.NotContain("class=");
        _model.Options[0]!.Tools.Should().BeNull();
    }

    /// <summary>
    /// A reply that is not a list of the right length makes the request be split, and a piece that still fails stays as
    /// it was.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_HtmlMessageWithBadReply_SplitsTheRequest()
    {
        var id = await AddHtmlMessageAsync();
        _model.Reply = content => content.Contains("Hello", StringComparison.Ordinal) && content.Contains("Bye", StringComparison.Ordinal)
            ? "not a list"
            : MapPieces(content, Translate);

        var parts = await TranslateAsync(id);

        _model.Prompts.Should().HaveCount(3);
        parts.Single(p => p.Kind == AiOutputKind.Html).Text.Should().Contain("世界").And.Contain("再见");
        parts.Should().NotContain(p => p.Kind == AiOutputKind.PartlyTranslated);
    }

    /// <summary>
    /// Chatter after the list, even with brackets in it, does not make the list unusable.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_HtmlMessageWithChatterAfterTheList_NeedsOneRequest()
    {
        var id = await AddHtmlMessageAsync();
        _model.Reply = content => MapPieces(content, Translate) + "\nNote: see [1] for details.";

        var parts = await TranslateAsync(id);

        _model.Prompts.Should().HaveCount(1);
        parts.Single(p => p.Kind == AiOutputKind.Html).Text.Should().Contain("世界");
    }

    /// <summary>
    /// A model that never returns a list costs a limited number of requests, not one per piece.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_HtmlMessageNeverAnsweredWithAList_StopsSplitting()
    {
        var html = MailMessage.Create(
            _message.AccountId,
            _message.FolderId,
            4,
            "many",
            "A",
            "a@example.com",
            "r",
            DateTimeOffset.UtcNow,
            "text",
            string.Concat(Enumerable.Range(0, 60).Select(i => $"<p>Paragraph {i} text</p>")));
        await _database.CreateMessageRepository().AddAsync(html, TestContext.Current.CancellationToken);
        _model.Reply = _ => "I cannot do that as a list.";

        var parts = await TranslateAsync(html.Id);

        _model.Prompts.Count.Should().BeLessThanOrEqualTo(61, "one batch, thirty for splitting and thirty for single pieces");
        parts.Should().NotContain(p => p.Kind == AiOutputKind.Html);
    }

    /// <summary>
    /// A piece whose markers are lost twice is translated between them: the model sees no marker and the format stays.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_HtmlMarkersLostTwice_TranslatesBetweenThem()
    {
        var id = await AddHtmlMessageAsync();
        _model.Reply = content => MapPieces(
            content, text => text.Contains("<x1>", StringComparison.Ordinal) ? "你好 世界" : Translate(text));

        var parts = await TranslateAsync(id);

        _model.Prompts.Should().HaveCount(3, "the batch, the retry and the parts between the markers");
        _model.Prompts[2][1].Text.Should().Contain("Hello").And.Contain("world").And.NotContain("<x1>");
        parts.Single(p => p.Kind == AiOutputKind.Html).Text.Should().Contain("你好 <b class=\"x\">世界</b>");
        parts.Should().NotContain(p => p.Kind == AiOutputKind.PartlyTranslated);
        _log.Warnings.Should().BeEmpty();
    }

    /// <summary>
    /// Bad pieces of one batch do not take away the splitting of a later batch.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_HtmlBadPiecesThenABatchWithoutAList_StillSplitsTheBatch()
    {
        var id = await AddHtmlMessageAsync(
            string.Concat(Enumerable.Range(0, 60).Select(i => $"<p><b>early {i}</b></p>")) + "<p>tail one</p><p>tail two</p>");
        _model.Reply = content => content.Contains("tail one", StringComparison.Ordinal) && content.Contains("tail two", StringComparison.Ordinal)
            ? "not a list"
            : MapPieces(content, text => text.StartsWith("tail", StringComparison.Ordinal) ? "尾" : "坏<x9/>");

        var parts = await TranslateAsync(id);

        parts.Single(p => p.Kind == AiOutputKind.Html).Text.Should().Contain("<p>尾</p><p>尾</p>");
        parts.Should().Contain(new AiOutput(AiOutputKind.PartlyTranslated, Done: 60));
    }

    /// <summary>
    /// A blank answer to the retry does not stop the piece from being translated between its markers.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_HtmlRetryBlankAfterLostMarkers_StillTranslatesBetweenThem()
    {
        var id = await AddHtmlMessageAsync();
        _model.Reply = content => MapPieces(
            content,
            text => !text.Contains("<x1>", StringComparison.Ordinal) ? Translate(text) : _model.Prompts.Count == 1 ? "你好 世界" : " ");

        var parts = await TranslateAsync(id);

        _model.Prompts.Should().HaveCount(3);
        parts.Single(p => p.Kind == AiOutputKind.Html).Text.Should().Contain("你好 <b class=\"x\">世界</b>");
    }

    /// <summary>
    /// A translation that is not put into the message is not given as text either.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_HtmlEveryPieceRejected_GivesNoText()
    {
        var id = await AddHtmlMessageAsync();
        _model.Reply = content => MapPieces(content, _ => "坏<x9/>");

        var parts = await TranslateAsync(id);

        parts.Should().NotContain(p => p.Kind == AiOutputKind.Text || p.Kind == AiOutputKind.Html);
    }

    /// <summary>
    /// A piece without markers is not asked a third time, and one with too many parts is not sent as parts.
    /// </summary>
    /// <param name="lines">How many lines separated by line breaks the piece has.</param>
    /// <returns>A task that completes when the test finished.</returns>
    [Theory]
    [InlineData(1)]
    [InlineData(61)]
    public async Task Translate_HtmlPieceNotFitForParts_IsOnlyRetried(int lines)
    {
        var id = await AddHtmlMessageAsync($"<p>{string.Join("<br>", Enumerable.Repeat("line", lines))}</p>");
        _model.Reply = content => MapPieces(content, _ => "坏<x999/>");

        await TranslateAsync(id);

        _model.Prompts.Should().HaveCount(2, "the batch and the retry");
    }

    /// <summary>
    /// A translation that loses a marker is not used for its piece, and the answer says so.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_HtmlMessageWithLostMarker_KeepsThePieceAndSaysSo()
    {
        var id = await AddHtmlMessageAsync();
        // The part "world" gets no words either, so translating between the markers fails too.
        _model.Reply = content => MapPieces(content, text => text switch
        {
            "world" => " ",
            _ when text.Contains("world", StringComparison.Ordinal) => "你好 世界",
            _ => Translate(text),
        });

        var parts = await TranslateAsync(id);

        var html = parts.Single(p => p.Kind == AiOutputKind.Html).Text;
        html.Should().Contain("Hello <b class=\"x\">world</b>").And.Contain("<p>再见</p>");
        parts.Should().Contain(new AiOutput(AiOutputKind.PartlyTranslated, Done: 1));
    }

    /// <summary>
    /// A piece whose translation lost a marker or is blank is asked again on its own and then used.
    /// </summary>
    /// <param name="faulty">What the first answer gives for the piece.</param>
    /// <returns>A task that completes when the test finished.</returns>
    [Theory]
    [InlineData("你好 世界")]
    [InlineData(" ")]
    public async Task Translate_HtmlPieceUnusable_IsAskedAgainOnItsOwn(string faulty)
    {
        var id = await AddHtmlMessageAsync();
        _model.Reply = content => MapPieces(
            content, text => _model.Prompts.Count == 1 && text.Contains("world", StringComparison.Ordinal) ? faulty : Translate(text));

        var parts = await TranslateAsync(id);

        _model.Prompts.Should().HaveCount(2);
        _model.Prompts[1][1].Text.Should().Contain("world").And.NotContain("Bye");
        parts.Single(p => p.Kind == AiOutputKind.Html).Text.Should().Contain("你好 <b class=\"x\">世界</b>");
        parts.Should().NotContain(p => p.Kind == AiOutputKind.PartlyTranslated);
        _log.Warnings.Should().BeEmpty();
    }

    /// <summary>
    /// A piece that got no list, in its batch and alone, is asked once more.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_HtmlPieceWithoutAList_IsAskedAgain()
    {
        var id = await AddHtmlMessageAsync();
        _model.Reply = content => content.Contains("Bye", StringComparison.Ordinal) && _model.Prompts.Count < 4
            ? "not a list"
            : MapPieces(content, Translate);

        var parts = await TranslateAsync(id);

        _model.Prompts.Should().HaveCount(4, "the batch, its two halves and one retry");
        parts.Single(p => p.Kind == AiOutputKind.Html).Text.Should().Contain("再见");
        parts.Should().NotContain(p => p.Kind == AiOutputKind.PartlyTranslated);
    }

    /// <summary>
    /// Asking again is limited, and the log says how many pieces stayed untranslated without their text.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_HtmlManyUnusablePieces_StopsAtTheBudget()
    {
        var id = await AddHtmlMessageAsync(
            "<p>Plain</p>" + string.Concat(Enumerable.Range(0, 40).Select(i => $"<p><b>private-{i}</b></p>")));
        _model.Reply = content => MapPieces(content, text => text == "Plain" ? "普通" : "private-answer<x9/>");

        var parts = await TranslateAsync(id);

        _model.Prompts.Should().HaveCount(31, "one batch and thirty retries");
        parts.Should().Contain(new AiOutput(AiOutputKind.PartlyTranslated, Done: 40));
        _log.Warnings.Should().ContainSingle().Which.Should().Contain(
            "40 of 41 pieces stayed untranslated: 0 without a list, 0 empty, 40 with different markers");
        _log.Messages.Should().NotContain(m => m.Contains("private-", StringComparison.Ordinal));
    }

    /// <summary>
    /// The log names each reason a piece stayed untranslated.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_HtmlPiecesStayUnusable_LogsTheReasons()
    {
        var id = await AddHtmlMessageAsync("<p><b>marked</b></p><p>blank</p><p>fine</p>");
        _model.Reply = content => MapPieces(content, text => text switch
        {
            "blank" => string.Empty,
            "fine" => "好",
            _ => "没有标记<x9/>",
        });

        await TranslateAsync(id);

        _log.Warnings.Should().ContainSingle().Which.Should().Contain(
            "2 of 3 pieces stayed untranslated: 0 without a list, 1 empty, 1 with different markers");
    }

    /// <summary>
    /// A model that never returns a list leaves every piece without one, which the log says.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_HtmlNeverAList_LogsThatNoListCame()
    {
        var id = await AddHtmlMessageAsync();
        _model.Reply = _ => "private-chatter";

        await TranslateAsync(id);

        _model.Prompts.Should().HaveCount(5, "the batch, its two halves and a retry of each");
        _log.Warnings.Should().ContainSingle().Which.Should().Contain(
            "2 of 2 pieces stayed untranslated: 2 without a list, 0 empty, 0 with different markers");
        _log.Messages.Should().NotContain(m => m.Contains("private-", StringComparison.Ordinal));
    }

    /// <summary>
    /// A service failure while asking again ends the retries but keeps the translation.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_HtmlRetryFails_KeepsTheTranslationAndStopsRetrying()
    {
        var id = await AddHtmlMessageAsync("<p><b>one</b></p><p><b>two</b></p><p>Bye</p>");
        _model.Reply = content => _model.Prompts.Count > 1
            ? throw new AiException(AiFailure.RateLimited)
            : MapPieces(content, text => text == "Bye" ? "再见" : "丢了标记");

        var parts = await TranslateAsync(id);

        _model.Prompts.Should().HaveCount(2);
        parts.Single(p => p.Kind == AiOutputKind.Html).Text.Should().Contain("再见").And.Contain("<b>one</b>");
        parts.Should().Contain(new AiOutput(AiOutputKind.PartlyTranslated, Done: 2));
        _log.Warnings.Should().Contain(m => m.Contains("RateLimited", StringComparison.Ordinal));
    }

    /// <summary>
    /// A kept translation is replayed with its HTML and does not ask the model again.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_HtmlMessageRepeated_ReplaysTheKeptHtml()
    {
        var id = await AddHtmlMessageAsync();
        _model.Reply = content => MapPieces(content, Translate);
        await TranslateAsync(id);

        var kept = await TranslateAsync(id);

        _model.Prompts.Should().ContainSingle();
        kept.Should().Contain(p => p.Kind == AiOutputKind.Html && p.Text.Contains("再见", StringComparison.Ordinal));
    }

    /// <summary>
    /// A plain-text translation keeps the quoted earlier messages, because the translation shows them too.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_PlainMessageWithQuote_SendsTheQuoteToo()
    {
        var quoted = MailMessage.Create(
            _message.AccountId, _message.FolderId, 2, "q", "A", "a@example.com", "r", DateTimeOffset.UtcNow, "new text\n\nOn Monday B wrote:\n> old line one\n> old line two");
        await _database.CreateMessageRepository().AddAsync(quoted, TestContext.Current.CancellationToken);
        _model.Pieces = ["ok"];

        await TranslateAsync(quoted.Id);

        _model.Prompts.Should().ContainSingle().Subject[1].Text.Should().Contain("> old line one").And.Contain("> old line two");
        _model.Prompts[0][0].Text.Should().Contain("line break");
    }

    /// <summary>
    /// A plain message longer than one request is translated whole, part by part, with its line breaks, and nothing is
    /// reported as cut.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_LongPlainMessage_SendsEveryPartAndJoinsThem()
    {
        var id = await AddPlainMessageAsync("first paragraph\n\nsecond paragraph\n\nthird paragraph");
        _settings.SetAi(_settings.Ai.WithService(p => p with { MaxInputCharacters = 20 }));
        _model.Reply = content => content.Contains("first", StringComparison.Ordinal) ? "\n一\n"
            : content.Contains("second", StringComparison.Ordinal) ? "二" : "三\n";

        var parts = await TranslateAsync(id);
        var kept = await TranslateAsync(id);

        _model.Prompts.Should().HaveCount(3);
        _model.Prompts[0][1].Text.Should().Contain("Subject: long-subject");
        _model.Prompts[1][1].Text.Should().Contain("second paragraph").And.NotContain("long-subject");
        _model.Prompts[2][0].Text.Should().Contain("part by part");
        parts.Should().OnlyContain(p => p.Kind == AiOutputKind.Text);
        string.Concat(parts.Select(p => p.Text)).Should().Be("一\n\n二\n\n三");
        kept.Should().Equal(new AiOutput(AiOutputKind.Text, "一\n\n二\n\n三"));
    }

    /// <summary>
    /// A part without an answer stays in its language and the answer says so.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_LongPlainMessagePartWithoutAnswer_KeepsTheOriginal()
    {
        var id = await AddPlainMessageAsync("first paragraph\n\nsecond paragraph");
        _settings.SetAi(_settings.Ai.WithService(p => p with { MaxInputCharacters = 20 }));
        _model.Reply = content => content.Contains("first", StringComparison.Ordinal) ? "一" : " ";

        var parts = await TranslateAsync(id);

        string.Concat(parts.Where(p => p.Kind == AiOutputKind.Text).Select(p => p.Text))
            .Should().Be("一\n\nsecond paragraph");
        parts.Should().Contain(new AiOutput(AiOutputKind.PartlyTranslated, Done: 1));
    }

    /// <summary>
    /// A refused part ends the translation, and nothing is kept.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_LongPlainMessageRefused_StopsAndKeepsNothing()
    {
        var id = await AddPlainMessageAsync("first paragraph\n\nsecond paragraph");
        _settings.SetAi(_settings.Ai.WithService(p => p with { MaxInputCharacters = 20 }));
        _model.Pieces = ["x"];
        _model.Finish = ChatFinishReason.ContentFilter;

        var parts = await TranslateAsync(id);

        parts[^1].Kind.Should().Be(AiOutputKind.Refused);
        _model.Prompts.Should().ContainSingle();
        (await _database.CreateAiResultStore().GetAsync(
            _message.AccountId, id, AiMessageTask.Translate, AiLanguage.SimplifiedChinese, TestContext.Current.CancellationToken))
            .Should().BeNull();
    }

    /// <summary>
    /// Once translating gets another service, nothing more is sent to the old one.
    /// </summary>
    /// <param name="html">Whether the message has an HTML body.</param>
    /// <returns>A task that completes when the test finished.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Translate_ServiceChangedMidway_SendsNothingMore(bool html)
    {
        var id = html
            ? await AddHtmlMessageAsync("<p>first paragraph</p><p>second paragraph</p>")
            : await AddPlainMessageAsync("first paragraph\n\nsecond paragraph");
        _settings.SetAi(_settings.Ai.WithService(p => p with { MaxInputCharacters = 20 }));
        _model.Reply = content =>
        {
            _settings.SetAi(_settings.Ai.Without(AiFeature.Translation));
            return html ? MapPieces(content, Translate) : "一";
        };

        var act = () => TranslateAsync(id);

        (await act.Should().ThrowAsync<AiException>()).Which.Failure.Should().Be(AiFailure.NotConfigured);
        _model.Prompts.Should().ContainSingle();
    }

    /// <summary>
    /// An HTML message longer than the input limit is translated whole in several requests.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_HtmlMessageAboveTheLimit_TranslatesEveryPiece()
    {
        var id = await AddHtmlMessageAsync("<p>Hello world, one</p><div>Hello world<br>Bye for now</div>");
        _settings.SetAi(_settings.Ai.WithService(p => p with { MaxInputCharacters = 18 }));
        _model.Reply = content => MapPieces(content, Translate);

        var parts = await TranslateAsync(id);

        _model.Prompts.Should().HaveCount(3);
        parts.Should().NotContain(p => p.Kind == AiOutputKind.InputTruncated || p.Kind == AiOutputKind.PartlyTranslated);
        parts.Single(p => p.Kind == AiOutputKind.Html).Text.Should().Contain("<div>你好 世界<br>再见 for now</div>");
    }

    /// <summary>
    /// The segment size of the service decides how many requests a long plain message takes, and a lower input limit
    /// wins over it.
    /// </summary>
    /// <param name="segment">The size.</param>
    /// <param name="limit">The input limit.</param>
    /// <param name="requests">How many requests are expected for about 12,000 characters.</param>
    /// <returns>A task that completes when the test finished.</returns>
    [Theory]
    [InlineData(AiTranslationSegment.Small, 12_000, 8)]
    [InlineData(AiTranslationSegment.Standard, 12_000, 4)]
    [InlineData(AiTranslationSegment.Large, 12_000, 2)]
    [InlineData(AiTranslationSegment.Large, 4_000, 4)]
    public async Task Translate_SegmentSize_DecidesTheRequests(AiTranslationSegment segment, int limit, int requests)
    {
        // Eight paragraphs of 1,500 characters: a part holds one, two or five of them.
        var id = await AddPlainMessageAsync(string.Join("\n\n", Enumerable.Repeat(new string('a', 1500), 8)));
        _settings.SetAi(_settings.Ai.WithService(p => p with { TranslationSegment = segment, MaxInputCharacters = limit }));
        _model.Pieces = ["ok"];

        await TranslateAsync(id);

        _model.Prompts.Should().HaveCount(requests);
    }

    /// <summary>
    /// The segment size also decides how many pieces of an HTML message one request carries.
    /// </summary>
    /// <param name="segment">The size.</param>
    /// <param name="requests">How many requests 120 short pieces take.</param>
    /// <returns>A task that completes when the test finished.</returns>
    [Theory]
    [InlineData(AiTranslationSegment.Small, 4)]
    [InlineData(AiTranslationSegment.Standard, 2)]
    [InlineData(AiTranslationSegment.Large, 1)]
    public async Task Translate_HtmlSegmentSize_DecidesThePiecesPerRequest(AiTranslationSegment segment, int requests)
    {
        var id = await AddHtmlMessageAsync(string.Concat(Enumerable.Repeat("<p>Bye</p>", 120)));
        _settings.SetAi(_settings.Ai.WithService(p => p with { TranslationSegment = segment }));
        _model.Reply = content => MapPieces(content, Translate);

        await TranslateAsync(id);

        _model.Prompts.Should().HaveCount(requests);
    }

    /// <summary>
    /// Parts translated into English are separated by a space after a Chinese sentence, but a link cut for its length
    /// stays whole.
    /// </summary>
    /// <param name="body">The body, longer than one part.</param>
    /// <param name="expected">The joined answer when every part is answered with itself.</param>
    /// <returns>A task that completes when the test finished.</returns>
    [Theory]
    [InlineData("今天下雨了很久很久。后来停了一会儿又开始下了。", "A。 B")]
    [InlineData("https://example.com/aaaaaaaaaaaaaaaaaaaaaa", "AB")]
    public async Task Translate_PartsCutWithoutWhitespace_JoinsThemByTheirEnding(string body, string expected)
    {
        var id = await AddPlainMessageAsync(body);
        _settings.SetAi(_settings.Ai.WithService(p => p with { MaxInputCharacters = body.Length - 8 }));
        var first = expected.StartsWith("A。", StringComparison.Ordinal) ? "A。" : "A";
        _model.Reply = _ => _model.Prompts.Count == 1 ? first : "B";

        await using var scope = _services.CreateAsyncScope();
        var answer = new System.Text.StringBuilder();
        await foreach (var part in scope.ServiceProvider.GetRequiredService<ISender>().CreateStream(
            new TranslateMessageQuery(_message.AccountId, id, AiLanguage.English), TestContext.Current.CancellationToken))
        {
            answer.Append(part.Text);
        }

        answer.ToString().Should().Be(expected);
    }

    /// <summary>
    /// A service taken away while pieces are asked again ends the translation, and nothing of it is kept.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_ServiceRemovedBeforeARetry_KeepsNothing()
    {
        var id = await AddHtmlMessageAsync("<p><b>one</b></p><p>Bye</p>");
        _model.Reply = content =>
        {
            _settings.SetAi(_settings.Ai.Without(AiFeature.Translation));
            return MapPieces(content, text => text == "Bye" ? "再见" : "丢了标记");
        };

        var act = () => TranslateAsync(id);

        (await act.Should().ThrowAsync<AiException>()).Which.Failure.Should().Be(AiFailure.NotConfigured);
        _model.Prompts.Should().ContainSingle();
        (await _database.CreateAiResultStore().GetAsync(
            _message.AccountId, id, AiMessageTask.Translate, AiLanguage.SimplifiedChinese, TestContext.Current.CancellationToken))
            .Should().BeNull();
    }

    /// <summary>
    /// A translation in one request also checks that the service is still the one before sending.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_ServiceRemovedBeforeTheOnlyRequest_SendsNothing()
    {
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddApplication()
            .AddSingleton<IAiSettings>(_settings)
            .AddSingleton<IAiClientFactory>(_model)
            .AddSingleton<ISecretStore>(new EmptySecrets())
            .AddScoped<IMessageRepository>(_ => _database.CreateMessageRepository())
            .AddScoped<ILabelRepository>(_ => _database.CreateLabelRepository())
            .AddScoped<IAiResultStore>(_ => new ActingStore(
                () => _settings.SetAi(_settings.Ai.Without(AiFeature.Translation))))
            .BuildServiceProvider();

        var act = () => TranslateAsync(_message.Id, services);

        (await act.Should().ThrowAsync<AiException>()).Which.Failure.Should().Be(AiFailure.NotConfigured);
        _model.Prompts.Should().BeEmpty();
    }

    /// <summary>
    /// A translation an earlier version made of the beginning only is not shown; asking makes a whole one.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_StoredCutTranslation_IsMadeAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        await _database.CreateAiResultStore().SaveAsync(
            _message.AccountId, _message.Id, AiMessageTask.Translate, AiLanguage.SimplifiedChinese, new AiResult("half", true, false), ct);
        _model.Pieces = ["whole"];
        await using var scope = _services.CreateAsyncScope();

        var kept = await scope.ServiceProvider.GetRequiredService<ISender>()
            .Send(new GetKeptTranslationQuery(_message.AccountId, _message.Id, AiLanguage.SimplifiedChinese), ct);
        var parts = await TranslateAsync(_message.Id);

        kept.Should().BeNull();
        parts.Should().Equal(new AiOutput(AiOutputKind.Text, "whole"));
    }

    /// <summary>
    /// An answer is stored in the database: after a restart (empty memory) and with other settings it is shown without
    /// asking the model, and a fresh request asks again and replaces it.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Summarize_StoredAnswer_SurvivesRestartAndIsReplacedOnlyWhenFresh()
    {
        _model.Pieces = ["first"];
        await SummarizeAsync();
        await using var restarted = BuildServices();
        _settings.SetAi(_settings.Ai.WithService(p => p with { Model = "another-model" }));

        var kept = await SummarizeAsync(restarted);
        _model.Prompts.Should().ContainSingle("the stored answer is used without asking");
        kept.Should().Equal(new AiOutput(AiOutputKind.Text, "first"));

        _model.Pieces = ["second"];
        await SummarizeAsync(restarted, fresh: true);
        _model.Prompts.Should().HaveCount(2);
        await using var again = BuildServices();
        (await SummarizeAsync(again)).Should().Equal(new AiOutput(AiOutputKind.Text, "second"));
        _model.Prompts.Should().HaveCount(2);
    }

    /// <summary>
    /// An answer is kept per language: asking for another language asks the model.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Summarize_OtherLanguage_AsksAgain()
    {
        _model.Pieces = ["english"];
        await SummarizeAsync();
        _model.Pieces = ["chinese"];
        await using var scope = _services.CreateAsyncScope();
        var query = new SummarizeMessageQuery(_message.AccountId, _message.Id, AiLanguage.SimplifiedChinese);
        var parts = new List<AiOutput>();
        await foreach (var part in scope.ServiceProvider.GetRequiredService<ISender>()
            .CreateStream(query, TestContext.Current.CancellationToken))
        {
            parts.Add(part);
        }

        parts.Should().Equal(new AiOutput(AiOutputKind.Text, "chinese"));
        _model.Prompts.Should().HaveCount(2);
    }

    /// <summary>
    /// A refused answer is not stored.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Summarize_Refused_StoresNothing()
    {
        _model.Pieces = ["x"];
        _model.Finish = ChatFinishReason.ContentFilter;
        await SummarizeAsync();

        await using var restarted = BuildServices();
        var stored = await _database.CreateAiResultStore().GetAsync(
            _message.AccountId, _message.Id, AiMessageTask.Summarize, AiLanguage.English, TestContext.Current.CancellationToken);

        stored.Should().BeNull();
    }

    /// <summary>
    /// A translation stored with its HTML comes back whole after a restart, the HTML first, with its untranslated count.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_StoredHtml_ReplaysHtmlBeforeText()
    {
        var id = await AddHtmlMessageAsync();
        _model.Reply = content => MapPieces(content, Translate);
        await TranslateAsync(id);
        await using var restarted = BuildServices();

        var kept = await TranslateAsync(id, restarted);

        _model.Prompts.Should().ContainSingle();
        kept.Select(p => p.Kind).Should().ContainInOrder(AiOutputKind.Html, AiOutputKind.Text);
        kept.Single(p => p.Kind == AiOutputKind.Html).Text.Should().Contain("再见");
    }

    /// <summary>
    /// A translation by pieces starts with its progress, so a caller knows it before any text arrives.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Translate_HtmlMessage_StartsWithProgress()
    {
        var id = await AddHtmlMessageAsync();
        _model.Reply = content => MapPieces(content, Translate);

        var parts = await TranslateAsync(id);

        parts[0].Should().Be(new AiOutput(AiOutputKind.Progress, Done: 0, Total: 2));
    }

    /// <summary>
    /// A kept translation is found for its language only, also after a restart and without a service, and looking for it
    /// never asks the model.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task GetKeptTranslation_StoredOrNot_NeverAsksTheModel()
    {
        var ct = TestContext.Current.CancellationToken;
        var id = await AddHtmlMessageAsync();
        _model.Reply = content => MapPieces(content, Translate);
        await TranslateAsync(id);
        await using var restarted = BuildServices();
        _settings.SetAi(_settings.Ai.Without(AiFeature.Translation));
        await using var scope = restarted.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var kept = await sender.Send(new GetKeptTranslationQuery(_message.AccountId, id, AiLanguage.SimplifiedChinese), ct);
        var other = await sender.Send(new GetKeptTranslationQuery(_message.AccountId, id, AiLanguage.English), ct);

        kept!.Html.Should().Contain("再见");
        other.Should().BeNull();
        _model.Prompts.Should().ContainSingle("only the translation itself asked");
    }

    /// <summary>
    /// A stored answer that cannot be read does not stop the request: the model is asked.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Summarize_UnreadableStore_AsksTheModel()
    {
        await using var scope = _services.CreateAsyncScope();
        await using var broken = new ServiceCollection()
            .AddLogging()
            .AddApplication()
            .AddSingleton<IAiSettings>(_settings)
            .AddSingleton<IAiClientFactory>(_model)
            .AddSingleton<ISecretStore>(new EmptySecrets())
            .AddScoped<IMessageRepository>(_ => _database.CreateMessageRepository())
            .AddScoped<ILabelRepository>(_ => _database.CreateLabelRepository())
            .AddScoped<IAiResultStore, ThrowingStore>()
            .BuildServiceProvider();
        _model.Pieces = ["answer"];

        var parts = await SummarizeAsync(broken);

        parts.Should().Equal(new AiOutput(AiOutputKind.Text, "answer"));
    }

    /// <summary>
    /// Seeds a message with a plain body only.
    /// </summary>
    /// <param name="body">The body.</param>
    /// <returns>The id of the message.</returns>
    private async Task<Guid> AddPlainMessageAsync(string body)
    {
        var plain = MailMessage.Create(
            _message.AccountId, _message.FolderId, 5, "long-subject", "A", "a@example.com", "r", DateTimeOffset.UtcNow, body);
        await _database.CreateMessageRepository().AddAsync(plain, TestContext.Current.CancellationToken);
        return plain.Id;
    }

    /// <summary>
    /// Seeds a message with an HTML body.
    /// </summary>
    /// <param name="body">The HTML; a small table and a paragraph when omitted.</param>
    /// <returns>The id of the message.</returns>
    private async Task<Guid> AddHtmlMessageAsync(
        string body = "<table><tr><td>Hello <b class=\"x\">world</b></td></tr></table><p>Bye</p><script>alert(1)</script>")
    {
        var html = MailMessage.Create(
            _message.AccountId,
            _message.FolderId,
            3,
            "html-subject",
            "A",
            "a@example.com",
            "r",
            DateTimeOffset.UtcNow,
            "Hello world Bye",
            body);
        await _database.CreateMessageRepository().AddAsync(html, TestContext.Current.CancellationToken);
        return html.Id;
    }

    /// <summary>
    /// The fake translation of one piece.
    /// </summary>
    /// <param name="text">The piece.</param>
    /// <returns>The translation.</returns>
    private static string Translate(string text)
    {
        return text.Replace("Hello", "你好", StringComparison.Ordinal)
            .Replace("world", "世界", StringComparison.Ordinal)
            .Replace("Bye", "再见", StringComparison.Ordinal);
    }

    /// <summary>
    /// Answers a request for pieces: reads the list out of the content and translates every string.
    /// </summary>
    /// <param name="content">The content of the request.</param>
    /// <param name="translate">The translation of one piece.</param>
    /// <returns>The JSON list.</returns>
    private static string MapPieces(string content, Func<string, string> translate)
    {
        var list = content[content.IndexOf('[', StringComparison.Ordinal)..(content.LastIndexOf(']') + 1)];
        var pieces = System.Text.Json.JsonSerializer.Deserialize<string[]>(list)!;
        return System.Text.Json.JsonSerializer.Serialize(pieces.Select(translate).ToArray());
    }

    /// <summary>
    /// Translates a message into Chinese.
    /// </summary>
    /// <param name="messageId">The message.</param>
    /// <returns>The parts of the answer.</returns>
    private Task<List<AiOutput>> TranslateAsync(Guid messageId)
    {
        return TranslateAsync(messageId, _services);
    }

    /// <summary>
    /// Translates a message into Chinese through other services.
    /// </summary>
    /// <param name="messageId">The message.</param>
    /// <param name="services">The services.</param>
    /// <returns>The parts of the answer.</returns>
    private async Task<List<AiOutput>> TranslateAsync(Guid messageId, IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var query = new TranslateMessageQuery(_message.AccountId, messageId, AiLanguage.SimplifiedChinese);
        var parts = new List<AiOutput>();
        await foreach (var part in scope.ServiceProvider.GetRequiredService<ISender>()
            .CreateStream(query, TestContext.Current.CancellationToken))
        {
            parts.Add(part);
        }

        return parts;
    }

    /// <summary>
    /// A store without answers that does something when it is read, between choosing the service and sending.
    /// </summary>
    private sealed class ActingStore(Action onRead) : IAiResultStore
    {
        /// <inheritdoc />
        public Task<AiResult?> GetAsync(
            Guid accountId, Guid messageId, AiMessageTask task, AiLanguage language, CancellationToken cancellationToken = default)
        {
            onRead();
            return Task.FromResult<AiResult?>(null);
        }

        /// <inheritdoc />
        public Task SaveAsync(
            Guid accountId, Guid messageId, AiMessageTask task, AiLanguage language, AiResult result, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// A store that always fails.
    /// </summary>
    private sealed class ThrowingStore : IAiResultStore
    {
        /// <inheritdoc />
        public Task<AiResult?> GetAsync(
            Guid accountId, Guid messageId, AiMessageTask task, AiLanguage language, CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("unreadable");
        }

        /// <inheritdoc />
        public Task SaveAsync(
            Guid accountId, Guid messageId, AiMessageTask task, AiLanguage language, AiResult result, CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("unwritable");
        }
    }

    /// <summary>
    /// A model answering with prepared pieces.
    /// </summary>
    private sealed class FakeModel : IAiClientFactory, IChatClient
    {
        /// <summary>
        /// Gets or sets the pieces of the answer.
        /// </summary>
        public string[] Pieces { get; set; } = [];

        /// <summary>
        /// Gets or sets the reason the answer ends with.
        /// </summary>
        public ChatFinishReason Finish { get; set; } = ChatFinishReason.Stop;

        /// <summary>
        /// Gets or sets a function answering by the sent content, used instead of <see cref="Pieces"/>.
        /// </summary>
        public Func<string, string>? Reply { get; set; }

        /// <summary>
        /// Gets the largest number of requests that ran at the same time.
        /// </summary>
        public int MostAtOnce { get; private set; }

        /// <summary>
        /// How many requests run now.
        /// </summary>
        private int _active;

        /// <summary>
        /// Gets the conversations received.
        /// </summary>
        public List<List<ChatMessage>> Prompts { get; } = [];

        /// <summary>
        /// Gets the options received.
        /// </summary>
        public List<ChatOptions?> Options { get; } = [];

        /// <summary>
        /// Gets the connections clients were created for.
        /// </summary>
        public List<AiConnection> Connections { get; } = [];

        /// <inheritdoc />
        public IChatClient Create(AiConnection connection)
        {
            Connections.Add(connection);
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
                Options.Add(options);
                MostAtOnce = Math.Max(MostAtOnce, ++_active);
            }

            try
            {
                if (Reply is not null)
                {
                    // Long enough for a second request to start while this one is still running.
                    await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
                }

                foreach (var piece in Reply is null ? Pieces : [Reply(prompt[1].Text)])
                {
                    await Task.Yield();
                    yield return new ChatResponseUpdate(ChatRole.Assistant, piece);
                }
            }
            finally
            {
                lock (Prompts)
                {
                    _active--;
                }
            }

            yield return new ChatResponseUpdate { FinishReason = Finish };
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

    /// <summary>
    /// Keeps the text of every log entry, exceptions included.
    /// </summary>
    private sealed class CapturingLoggerProvider : ILoggerProvider, ILogger
    {
        /// <summary>
        /// Gets the texts.
        /// </summary>
        public List<string> Messages { get; } = [];

        /// <summary>
        /// Gets the texts of the warnings.
        /// </summary>
        public List<string> Warnings { get; } = [];

        /// <inheritdoc />
        public ILogger CreateLogger(string categoryName)
        {
            return this;
        }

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
            Messages.Add($"{formatter(state, exception)} {exception}");
            if (logLevel == LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            // Nothing is held.
        }
    }
}
