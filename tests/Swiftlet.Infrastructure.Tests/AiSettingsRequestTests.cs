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
    /// Switching on tests the service, saves the settings, confirms the destination and keeps the key out of the settings.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task EnableAi_ServiceAnswers_ConfirmsTheDestinationAndStoresTheKey()
    {
        await EnableAsync("https://api.anthropic.com", " key-1 ");

        _settings.Ai.IsReady.Should().BeTrue();
        _settings.Ai.ConfirmedDestination.Should().Be("Claude|https://api.anthropic.com");
        _settings.Ai.ToString().Should().NotContain("key-1");
        var stored = await Keys().GetAsync(
            AiProvider.Claude, new Uri("https://api.anthropic.com/v1"), TestContext.Current.CancellationToken);
        stored.Should().Be("key-1");
        _clients.Connections.Should().ContainSingle().Which.ApiKey.Should().Be("key-1");
    }

    /// <summary>
    /// A service that does not answer leaves the settings, the agreement and the key store untouched, so AI is not on.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task EnableAi_ServiceFails_ChangesNothing()
    {
        _clients.Failure = new AiException(AiFailure.Unauthorized, 401);

        var act = () => EnableAsync("https://api.anthropic.com", "key-1");

        await act.Should().ThrowAsync<AiException>();
        _settings.Ai.Should().Be(AiConfiguration.Default);
        _settings.Ai.IsReady.Should().BeFalse();
        _secrets.Values.Should().BeEmpty();
    }

    /// <summary>
    /// A failed test of a changed service keeps the service that is in use.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task EnableAi_ChangedServiceFails_KeepsTheServiceInUse()
    {
        await EnableAsync("https://api.anthropic.com", "key-1");
        var before = _settings.Ai;
        _clients.Failure = new AiException(AiFailure.Unavailable, null);

        var act = () => EnableAsync("https://gateway.example.com", "key-2");

        await act.Should().ThrowAsync<AiException>();
        _settings.Ai.Should().Be(before);
        _settings.Ai.IsReady.Should().BeTrue();
    }

    /// <summary>
    /// A caller that gave up while the service was being tested sees nothing saved, so AI cannot switch itself on after
    /// it was switched off.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task EnableAi_CancelledDuringTest_SavesNothing()
    {
        using var source = new CancellationTokenSource();
        _clients.OnRequest = source.Cancel;
        var command = new EnableAiCommand(AiProvider.Claude, "https://api.anthropic.com", "m", 12_000, "key-1");

        var act = async () => await new EnableAiCommandHandler(_settings, Keys(), _clients).Handle(command, source.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _settings.Ai.Should().Be(AiConfiguration.Default);
        _secrets.Values.Should().BeEmpty();
    }

    /// <summary>
    /// The automatic classification choices are saved without touching whether AI is on, and are off and allowed by
    /// default.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SetAiOptions_AutoClassify_IsSavedAndOffByDefault()
    {
        await EnableAsync("https://api.anthropic.com", "key-1");
        _settings.Ai.Should().Match<AiConfiguration>(a => !a.AutoClassifyNewMail && a.AutoCreateLabels && !a.IsAutoClassifyActive);

        await new SetAiOptionsCommandHandler(_settings)
            .Handle(new SetAiOptionsCommand(true, false), TestContext.Current.CancellationToken);

        _settings.Ai.Should().Match<AiConfiguration>(a =>
            a.IsReady && a.AutoClassifyNewMail && !a.AutoCreateLabels && a.IsAutoClassifyActive);
        new SetAiOptionsCommand(true, false).DescribeForLog(new LogNames())
            .Should().Contain("auto classify True").And.Contain("auto create labels False");
    }

    /// <summary>
    /// The automatic classification needs AI to be ready: switched off, or an unconfirmed destination, stops it.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task IsAutoClassifyActive_AiNotReady_IsFalse()
    {
        await EnableAsync("https://api.anthropic.com", "key-1");
        await new SetAiOptionsCommandHandler(_settings)
            .Handle(new SetAiOptionsCommand(true, true), TestContext.Current.CancellationToken);
        _settings.Ai.IsAutoClassifyActive.Should().BeTrue();

        (_settings.Ai with { IsEnabled = false }).IsAutoClassifyActive.Should().BeFalse();
        (_settings.Ai with { ConfirmedDestination = "Claude|https://elsewhere.example" }).IsAutoClassifyActive.Should().BeFalse();
    }

    /// <summary>
    /// Saving only the switches never switches AI on, even for a destination nobody agreed to.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SetAiOptions_AiOff_StaysOffAndKeepsTheService()
    {
        var handler = new SetAiOptionsCommandHandler(_settings);

        await handler.Handle(new SetAiOptionsCommand(true, false), TestContext.Current.CancellationToken);

        _settings.Ai.Should().Match<AiConfiguration>(a =>
            !a.IsEnabled && a.AutoClassifyNewMail && !a.AutoCreateLabels
            && a.Endpoint == AiConfiguration.Default.Endpoint && a.Model == AiConfiguration.Default.Model
            && a.ConfirmedDestination == null);
        _settings.Ai.IsReady.Should().BeFalse();
    }

    /// <summary>
    /// A key entered for one host is not handed out for another.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task GetAsync_OtherHost_ReturnsNoKey()
    {
        await EnableAsync("https://api.anthropic.com", "key-1");

        var key = await Keys().GetAsync(
            AiProvider.Claude, new Uri("https://gateway.example.com"), TestContext.Current.CancellationToken);

        key.Should().BeNull();
    }

    /// <summary>
    /// Saving without a typed key keeps the stored one.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task EnableAi_NoKeyTyped_UsesAndKeepsTheStoredKey()
    {
        await EnableAsync("https://api.anthropic.com", "key-1");

        await EnableAsync("https://api.anthropic.com", null);

        _clients.Connections.Last().ApiKey.Should().Be("key-1");
        _secrets.Values.Values.Should().ContainSingle().Which.Should().Contain("key-1");
    }

    /// <summary>
    /// Switching off keeps the earlier consent and makes the settings not ready.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task DisableAi_Enabled_KeepsTheConsentAndServiceAndIsNotReady()
    {
        await EnableAsync("https://api.anthropic.com", "key-1");

        await new DisableAiCommandHandler(_settings).Handle(new DisableAiCommand(), TestContext.Current.CancellationToken);

        _settings.Ai.IsReady.Should().BeFalse();
        _settings.Ai.ConfirmedDestination.Should().Be("Claude|https://api.anthropic.com");
        _settings.Ai.Endpoint.Should().Be("https://api.anthropic.com");
        _secrets.Values.Should().ContainSingle();
    }

    /// <summary>
    /// An address that would send content unprotected cannot be switched on.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task EnableAi_PlainHttpToAnotherHost_ThrowsWithoutAskingTheService()
    {
        var act = () => EnableAsync("http://example.com/v1", "key");

        await act.Should().ThrowAsync<ArgumentException>();
        _settings.Ai.IsEnabled.Should().BeFalse();
        _secrets.Values.Should().BeEmpty();
        _clients.Connections.Should().BeEmpty();
    }

    /// <summary>
    /// The log description and the text form of the commands never hold the key.
    /// </summary>
    [Fact]
    public void Commands_WithKey_DescribeWithoutIt()
    {
        var save = new EnableAiCommand(AiProvider.Claude, "https://api.anthropic.com", "m", 1000, "key-1");
        var test = new TestAiConnectionCommand(AiProvider.Claude, "https://api.anthropic.com", "m", "key-1");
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
        await EnableAsync("https://api.anthropic.com", "key-1");
        var clients = _clients;
        var handler = new TestAiConnectionCommandHandler(clients, Keys());

        await handler.Handle(
            new TestAiConnectionCommand(AiProvider.Claude, "https://api.anthropic.com", "m", " "),
            TestContext.Current.CancellationToken);

        clients.Connections.Last().ApiKey.Should().Be("key-1");
        clients.Prompts.Should().NotBeEmpty();
        clients.Prompts.Last().Should().Be("Reply with the single word OK.");
    }

    /// <summary>
    /// Removing a key empties the secret store.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task RemoveAiKey_StoredKey_IsRemoved()
    {
        await EnableAsync("https://api.anthropic.com", "key-1");

        await new RemoveAiKeyCommandHandler(Keys())
            .Handle(new RemoveAiKeyCommand(AiProvider.Claude), TestContext.Current.CancellationToken);

        _secrets.Values.Should().BeEmpty();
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
    /// Settings pointing somewhere else than the confirmed destination are not ready.
    /// </summary>
    [Fact]
    public void IsReady_EndpointChangedOutsideTheApp_IsFalse()
    {
        var settings = AiConfiguration.Default with
        {
            IsEnabled = true,
            Endpoint = "https://other.example.com",
            ConfirmedDestination = "Claude|https://api.anthropic.com",
        };

        settings.IsReady.Should().BeFalse();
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
    /// Runs the enable command for Claude.
    /// </summary>
    /// <param name="endpoint">The address.</param>
    /// <param name="key">The typed key.</param>
    /// <returns>A task that completes when the command ran.</returns>
    private async Task EnableAsync(string endpoint, string? key)
    {
        var command = new EnableAiCommand(AiProvider.Claude, endpoint, "m", 12_000, key);
        await new EnableAiCommandHandler(_settings, Keys(), _clients).Handle(command, TestContext.Current.CancellationToken);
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
