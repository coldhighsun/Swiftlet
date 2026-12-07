using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Microsoft.Extensions.AI;
using Swiftlet.Application.Abstractions;
using Swiftlet.Application.Ai;
using Swiftlet.Application.Logging;

namespace Swiftlet.Infrastructure.Tests;

/// <summary>
/// Tests the AI settings commands and the API key store.
/// </summary>
public sealed class AiSettingsRequestTests : IDisposable
{
    /// <summary>
    /// The identifier of the first service.
    /// </summary>
    private static readonly Guid First = Guid.NewGuid();

    /// <summary>
    /// The identifier of the second service.
    /// </summary>
    private static readonly Guid Second = Guid.NewGuid();

    /// <summary>
    /// The settings the commands change.
    /// </summary>
    private readonly DisabledAiSettings _settings = new();

    /// <summary>
    /// The secret store behind the key store.
    /// </summary>
    private readonly DictionarySecrets _secrets = new();

    /// <summary>
    /// The client factory that stands in for the service.
    /// </summary>
    private readonly RecordingClientFactory _clients = new();

    /// <summary>
    /// Saving tests the service, confirms the destination, keeps the key out of the settings and assigns nothing.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SaveAiProfile_ServiceAnswers_StoresTheServiceAndKey()
    {
        await SaveAsync(First, "One", "https://api.anthropic.com", " key-1 ");

        var profile = _settings.Ai.Profiles.Should().ContainSingle().Which;
        profile.IsReady.Should().BeTrue();
        profile.ConfirmedDestination.Should().Be("Claude|https://api.anthropic.com");
        profile.ToString().Should().NotContain("key-1");
        _settings.Ai.Assignments.Should().Be(new AiAssignments());
        var stored = await Keys().GetAsync(
            First, AiProvider.Claude, new Uri("https://api.anthropic.com/v1"), TestContext.Current.CancellationToken);
        stored.Should().Be("key-1");
        _clients.Connections.Should().ContainSingle().Which.ApiKey.Should().Be("key-1");
    }

    /// <summary>
    /// A service that does not answer leaves the settings and the key store untouched.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SaveAiProfile_ServiceFails_ChangesNothing()
    {
        _clients.Failure = new AiException(AiFailure.Unauthorized, 401);

        var act = () => SaveAsync(First, "One", "https://api.anthropic.com", "key-1");

        await act.Should().ThrowAsync<AiException>();
        _settings.Ai.Should().Be(AiConfiguration.Default);
        _secrets.Values.Should().BeEmpty();
    }

    /// <summary>
    /// A failed test of a changed service keeps the saved one.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SaveAiProfile_ChangedServiceFails_KeepsTheSavedOne()
    {
        await SaveAsync(First, "One", "https://api.anthropic.com", "key-1");
        var before = _settings.Ai;
        _clients.Failure = new AiException(AiFailure.Unavailable, null);

        var act = () => SaveAsync(First, "One", "https://gateway.example.com", "key-2");

        await act.Should().ThrowAsync<AiException>();
        _settings.Ai.Should().Be(before);
    }

    /// <summary>
    /// A caller that gave up while the service was being tested sees nothing saved.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SaveAiProfile_CancelledDuringTest_SavesNothing()
    {
        using var source = new CancellationTokenSource();
        _clients.OnRequest = source.Cancel;
        var command = new SaveAiProfileCommand(
            First, "One", AiProvider.Claude, "https://api.anthropic.com", "m", 12_000, "key-1");

        var act = async () =>
            await new SaveAiProfileCommandHandler(_settings, Keys(), _clients).Handle(command, source.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _settings.Ai.Should().Be(AiConfiguration.Default);
        _secrets.Values.Should().BeEmpty();
    }

    /// <summary>
    /// Two services cannot share a name, whatever the case.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SaveAiProfile_NameOfAnotherService_Throws()
    {
        await SaveAsync(First, "One", "https://api.anthropic.com", "key-1");

        var act = () => SaveAsync(Second, " one ", "https://gateway.example.com", "key-2");

        await act.Should().ThrowAsync<ArgumentException>();
        _settings.Ai.Profiles.Should().ContainSingle();
        _secrets.Values.Should().ContainSingle();
    }

    /// <summary>
    /// Saving without a typed key keeps the stored one, and saving again replaces the service.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SaveAiProfile_NoKeyTyped_UsesAndKeepsTheStoredKey()
    {
        await SaveAsync(First, "One", "https://api.anthropic.com", "key-1");

        await SaveAsync(First, "Renamed", "https://api.anthropic.com", null);

        _clients.Connections.Last().ApiKey.Should().Be("key-1");
        _settings.Ai.Profiles.Should().ContainSingle().Which.Name.Should().Be("Renamed");
        _secrets.Values.Values.Should().ContainSingle().Which.Should().Contain("key-1");
    }

    /// <summary>
    /// Two services of the same provider keep their own keys.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SaveAiProfile_SameProvider_KeepsSeparateKeys()
    {
        await SaveAsync(First, "One", "https://api.anthropic.com", "key-1");
        await SaveAsync(Second, "Two", "https://api.anthropic.com", "key-2");

        var token = TestContext.Current.CancellationToken;
        var endpoint = new Uri("https://api.anthropic.com");
        (await Keys().GetAsync(First, AiProvider.Claude, endpoint, token)).Should().Be("key-1");
        (await Keys().GetAsync(Second, AiProvider.Claude, endpoint, token)).Should().Be("key-2");
    }

    /// <summary>
    /// Each feature uses the service chosen for it, and a feature without one is not available.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task AssignAiFeature_SavedService_MakesOnlyThatFeatureAvailable()
    {
        await SaveAsync(First, "One", "https://api.anthropic.com", "key-1");

        await AssignAsync(AiFeature.Translation, First);

        _settings.Ai.ProfileFor(AiFeature.Translation)!.Id.Should().Be(First);
        _settings.Ai.IsAvailable(AiFeature.Summary).Should().BeFalse();
        _settings.Ai.IsAvailable(AiFeature.Writing).Should().BeFalse();
        _settings.Ai.IsAvailable(AiFeature.Classification).Should().BeFalse();

        await AssignAsync(AiFeature.Translation, null);

        _settings.Ai.IsAvailable(AiFeature.Translation).Should().BeFalse();
    }

    /// <summary>
    /// A service that does not exist cannot be assigned.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task AssignAiFeature_UnknownService_Throws()
    {
        var act = () => AssignAsync(AiFeature.Summary, First);

        await act.Should().ThrowAsync<InvalidOperationException>();
        _settings.Ai.Should().Be(AiConfiguration.Default);
    }

    /// <summary>
    /// Removing a service takes its key and its assignments, and leaves the others.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task DeleteAiProfile_AssignedService_RemovesKeyAndAssignments()
    {
        await SaveAsync(First, "One", "https://api.anthropic.com", "key-1");
        await SaveAsync(Second, "Two", "https://gateway.example.com", "key-2");
        await AssignAsync(AiFeature.Summary, First);
        await AssignAsync(AiFeature.Writing, Second);

        await new DeleteAiProfileCommandHandler(_settings, Keys())
            .Handle(new DeleteAiProfileCommand(First), TestContext.Current.CancellationToken);

        _settings.Ai.Profiles.Should().ContainSingle().Which.Id.Should().Be(Second);
        _settings.Ai.Assignments.Should().Be(new AiAssignments(Writing: Second));
        _secrets.Values.Keys.Should().ContainSingle().Which.Should().Be(AiKeyStore.SecretName(Second));
    }

    /// <summary>
    /// The service taken over from an earlier version still finds its key, and removing it removes that key.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task GetAsync_MigratedService_ReadsTheKeyStoredByEarlierVersions()
    {
        var token = TestContext.Current.CancellationToken;
        var endpoint = new Uri("https://api.anthropic.com");
        _secrets.Values[AiKeyStore.LegacySecretName(AiProvider.Claude)] =
            """{"Destination":"Claude|https://api.anthropic.com","Key":"old-key"}""";

        (await Keys().GetAsync(AiProfile.MigratedId, AiProvider.Claude, endpoint, token)).Should().Be("old-key");
        (await Keys().GetAsync(First, AiProvider.Claude, endpoint, token)).Should().BeNull();

        await Keys().RemoveAsync(AiProfile.MigratedId, token);

        _secrets.Values.Should().BeEmpty();
    }

    /// <summary>
    /// The automatic classification can be switched on only while classifying has a service.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SetAiOptions_AutoClassify_NeedsAServiceForClassifying()
    {
        await SaveAsync(First, "One", "https://api.anthropic.com", "key-1");
        _settings.Ai.Should().Match<AiConfiguration>(a => !a.AutoClassifyNewMail && a.AutoCreateLabels);

        await SetOptionsAsync(true, false);

        _settings.Ai.AutoClassifyNewMail.Should().BeFalse();
        _settings.Ai.AutoCreateLabels.Should().BeFalse();

        await AssignAsync(AiFeature.Classification, First);
        await SetOptionsAsync(true, false);

        _settings.Ai.IsAutoClassifyActive.Should().BeTrue();
        new SetAiOptionsCommand(true, false).DescribeForLog(new LogNames())
            .Should().Contain("auto classify True").And.Contain("auto create labels False");
    }

    /// <summary>
    /// Taking the service of the classification away switches the automatic one off, so a later choice does not start it.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AutoClassify_ServiceTakenAway_IsSwitchedOff(bool delete)
    {
        await SaveAsync(First, "One", "https://api.anthropic.com", "key-1");
        await SaveAsync(Second, "Two", "https://gateway.example.com", "key-2");
        await AssignAsync(AiFeature.Classification, First);
        await SetOptionsAsync(true, true);

        if (delete)
        {
            await DeleteAsync(First);
        }
        else
        {
            await AssignAsync(AiFeature.Classification, null);
        }

        await AssignAsync(AiFeature.Classification, Second);

        _settings.Ai.AutoClassifyNewMail.Should().BeFalse();
    }

    /// <summary>
    /// A service whose key cannot be removed stays, so deleting it can be tried again.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task DeleteAiProfile_KeyRemovalFails_KeepsTheService()
    {
        await SaveAsync(First, "One", "https://api.anthropic.com", "key-1");
        _secrets.FailRemoval = true;

        var act = () => DeleteAsync(First);

        await act.Should().ThrowAsync<IOException>();
        _settings.Ai.Profiles.Should().ContainSingle();

        _secrets.FailRemoval = false;
        await DeleteAsync(First);

        _settings.Ai.Profiles.Should().BeEmpty();
        _secrets.Values.Should().BeEmpty();
    }

    /// <summary>
    /// When the settings cannot be written, the key store is left as it was.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SaveAiProfile_SettingsCannotBeWritten_RestoresTheKey(bool existing)
    {
        if (existing)
        {
            await SaveAsync(First, "One", "https://api.anthropic.com", "key-1");
        }

        var before = _secrets.Values.ToDictionary();
        var settings = new FailingSettings(_settings.Ai);
        var command = new SaveAiProfileCommand(
            First, "One", AiProvider.Claude, "https://gateway.example.com", "m", 12_000, "key-2");

        var act = async () => await new SaveAiProfileCommandHandler(settings, Keys(), _clients)
            .Handle(command, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<IOException>();
        _secrets.Values.Should().BeEquivalentTo(before);
    }

    /// <summary>
    /// A key entered for one host is not handed out for another.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task GetAsync_OtherHost_ReturnsNoKey()
    {
        await SaveAsync(First, "One", "https://api.anthropic.com", "key-1");

        var key = await Keys().GetAsync(
            First, AiProvider.Claude, new Uri("https://gateway.example.com"), TestContext.Current.CancellationToken);

        key.Should().BeNull();
    }

    /// <summary>
    /// An address that would send content unprotected cannot be saved.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SaveAiProfile_PlainHttpToAnotherHost_ThrowsWithoutAskingTheService()
    {
        var act = () => SaveAsync(First, "One", "http://example.com/v1", "key");

        await act.Should().ThrowAsync<ArgumentException>();
        _settings.Ai.Profiles.Should().BeEmpty();
        _secrets.Values.Should().BeEmpty();
        _clients.Connections.Should().BeEmpty();
    }

    /// <summary>
    /// The log description and the text form of the commands never hold the key.
    /// </summary>
    [Fact]
    public void Commands_WithKey_DescribeWithoutIt()
    {
        var save = new SaveAiProfileCommand(
            First, "One", AiProvider.Claude, "https://api.anthropic.com", "m", 1000, "key-1");
        var test = new TestAiConnectionCommand(First, AiProvider.Claude, "https://api.anthropic.com", "m", "key-1");
        var connection = new AiConnection(AiProvider.Claude, new Uri("https://api.anthropic.com"), "m", "key-1");

        new[] { save.DescribeForLog(new LogNames()), save.ToString(), test.ToString(), connection.ToString() }
            .Should().AllSatisfy(text => text.Should().NotContain("key-1"));
    }

    /// <summary>
    /// The connection test uses the stored key when none was typed, and sends no mail content.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task TestAiConnection_NoKeyTyped_UsesTheStoredKey()
    {
        await SaveAsync(First, "One", "https://api.anthropic.com", "key-1");
        var handler = new TestAiConnectionCommandHandler(_clients, Keys());

        await handler.Handle(
            new TestAiConnectionCommand(First, AiProvider.Claude, "https://api.anthropic.com", "m", " "),
            TestContext.Current.CancellationToken);

        _clients.Connections.Last().ApiKey.Should().Be("key-1");
        _clients.Prompts.Last().Should().Be("Reply with the single word OK.");
    }

    /// <summary>
    /// Only https and loopback http addresses without credentials or query are accepted.
    /// </summary>
    /// <param name="text">The address.</param>
    /// <param name="expected">Whether it is acceptable.</param>
    [Theory]
    [InlineData("https://api.anthropic.com", true)]
    [InlineData("http://localhost:11434/v1", true)]
    [InlineData("http://127.0.0.1:1234/v1", true)]
    [InlineData("http://[::1]:1234/v1", true)]
    [InlineData("http://192.168.1.5:11434/v1", false)]
    [InlineData("http://localhost.example.com/v1", false)]
    [InlineData("https://user:secret@example.com", false)]
    [InlineData("https://example.com/v1?key=1", false)]
    [InlineData("file:///c:/temp", false)]
    [InlineData("example.com", false)]
    [InlineData("", false)]
    public void TryParse_Address_AcceptsOnlySafeOnes(string text, bool expected)
    {
        AiEndpoint.TryParse(text, out _).Should().Be(expected);
    }

    /// <summary>
    /// A service pointing somewhere else than the confirmed destination is not ready.
    /// </summary>
    [Fact]
    public void IsReady_EndpointChangedOutsideTheApp_IsFalse()
    {
        var profile = new AiProfile(
            First, "One", AiProvider.Claude, "https://other.example.com", "m", 12_000, "Claude|https://api.anthropic.com");

        profile.IsReady.Should().BeFalse();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _clients.Dispose();
    }

    /// <summary>
    /// Creates a key store over the test secrets.
    /// </summary>
    /// <returns>The store.</returns>
    private AiKeyStore Keys()
    {
        return new AiKeyStore(_secrets);
    }

    /// <summary>
    /// Runs the save command for a Claude service.
    /// </summary>
    /// <param name="id">The service.</param>
    /// <param name="name">Its name.</param>
    /// <param name="endpoint">The address.</param>
    /// <param name="key">The typed key.</param>
    /// <returns>A task that completes when the command ran.</returns>
    private async Task SaveAsync(Guid id, string name, string endpoint, string? key)
    {
        var command = new SaveAiProfileCommand(id, name, AiProvider.Claude, endpoint, "m", 12_000, key);
        await new SaveAiProfileCommandHandler(_settings, Keys(), _clients)
            .Handle(command, TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Runs the assign command.
    /// </summary>
    /// <param name="feature">The feature.</param>
    /// <param name="id">The service.</param>
    /// <returns>A task that completes when the command ran.</returns>
    private async Task AssignAsync(AiFeature feature, Guid? id)
    {
        await new AssignAiFeatureCommandHandler(_settings)
            .Handle(new AssignAiFeatureCommand(feature, id), TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Runs the delete command.
    /// </summary>
    /// <param name="id">The service.</param>
    /// <returns>A task that completes when the command ran.</returns>
    private async Task DeleteAsync(Guid id)
    {
        await new DeleteAiProfileCommandHandler(_settings, Keys())
            .Handle(new DeleteAiProfileCommand(id), TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Runs the command that saves the automatic classification switches.
    /// </summary>
    /// <param name="classify">Whether new mail is classified.</param>
    /// <param name="create">Whether labels may be created.</param>
    /// <returns>A task that completes when the command ran.</returns>
    private async Task SetOptionsAsync(bool classify, bool create)
    {
        await new SetAiOptionsCommandHandler(_settings)
            .Handle(new SetAiOptionsCommand(classify, create), TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Settings that cannot be written.
    /// </summary>
    /// <param name="saved">What was saved before.</param>
    private sealed class FailingSettings(AiConfiguration saved) : IAiSettings
    {
        /// <inheritdoc />
        public AiConfiguration Ai => saved;

        /// <inheritdoc />
        public event EventHandler? AiChanged
        {
            add { }
            remove { }
        }

        /// <inheritdoc />
        public void SetAi(AiConfiguration value)
        {
            throw new IOException("disk full");
        }
    }

    /// <summary>
    /// A secret store held in memory.
    /// </summary>
    private sealed class DictionarySecrets : ISecretStore
    {
        /// <summary>
        /// Gets the stored secrets.
        /// </summary>
        public Dictionary<string, string> Values { get; } = [];

        /// <summary>
        /// Gets or sets a value indicating whether removing a secret fails.
        /// </summary>
        public bool FailRemoval { get; set; }

        /// <inheritdoc />
        public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Values.GetValueOrDefault(key));
        }

        /// <inheritdoc />
        public Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
        {
            Values[key] = value;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            if (FailRemoval)
            {
                throw new IOException("locked");
            }

            Values.Remove(key);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// A client factory that records what it was asked to do.
    /// </summary>
    private sealed class RecordingClientFactory : IAiClientFactory, IChatClient
    {
        /// <summary>
        /// Gets the connections clients were created for.
        /// </summary>
        public List<AiConnection> Connections { get; } = [];

        /// <summary>
        /// Gets the texts sent.
        /// </summary>
        public List<string> Prompts { get; } = [];

        /// <summary>
        /// Gets or sets the failure every request ends with, or <see langword="null"/> when the service answers.
        /// </summary>
        public AiException? Failure { get; set; }

        /// <summary>
        /// Gets or sets an action run when a request arrives, or <see langword="null"/>.
        /// </summary>
        public Action? OnRequest { get; set; }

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
            Prompts.AddRange(messages.Select(m => m.Text));
            OnRequest?.Invoke();
            if (Failure is not null)
            {
                throw Failure;
            }

            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "OK")));
        }

        /// <inheritdoc />
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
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
}
