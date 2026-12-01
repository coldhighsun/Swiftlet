using AwesomeAssertions;
using Mediator;
using Swiftlet.Application.Ai;
using Swiftlet.Desktop.Settings;
using Swiftlet.Desktop.ViewModels.Settings;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests <see cref="AiSettingsViewModel"/> and the storage of the AI settings.
/// </summary>
public sealed class AiSettingsViewModelTests
{
    /// <summary>
    /// The saved settings.
    /// </summary>
    private readonly DisabledAiSettings _settings = new();

    /// <summary>
    /// The dispatcher.
    /// </summary>
    private readonly FakeDispatcher _dispatcher = new();

    /// <summary>
    /// The dialogs.
    /// </summary>
    private readonly FakeDialogService _dialogs = new();

    /// <summary>
    /// Whether the fake key store holds a key.
    /// </summary>
    private bool _hasKey;

    /// <summary>
    /// Initializes a new instance of the <see cref="AiSettingsViewModelTests"/> class.
    /// </summary>
    public AiSettingsViewModelTests()
    {
        _dispatcher.On<HasAiKeyQuery>(_ => _hasKey);
        _dispatcher.On<SaveAiSettingsCommand>(_ => Unit.Value);
        _dispatcher.On<SetAiOptionsCommand>(_ => Unit.Value);
        _dispatcher.On<TestAiConnectionCommand>(_ => Unit.Value);
        _dispatcher.On<RemoveAiKeyCommand>(_ =>
        {
            _hasKey = false;
            return Unit.Value;
        });
    }

    /// <summary>
    /// A new installation shows Claude, switched off.
    /// </summary>
    [Fact]
    public void Constructor_DefaultSettings_ShowsClaudeSwitchedOff()
    {
        var viewModel = Create();

        viewModel.IsEnabled.Should().BeFalse();
        viewModel.Endpoint.Should().Be("https://api.anthropic.com");
        viewModel.Model.Should().Be("claude-opus-5-5");
        viewModel.ModelSuggestions.Should().Equal(AiModels.Claude);
    }

    /// <summary>
    /// Selecting another provider shows its suggestions and drops the typed key; selecting the saved one again restores
    /// the saved values.
    /// </summary>
    [Fact]
    public void SelectedProvider_Changed_FillsInAddressAndModel()
    {
        var viewModel = Create();
        viewModel.ApiKey = "key";

        viewModel.SelectedProvider = viewModel.ProviderOptions[1];

        viewModel.Endpoint.Should().Be("http://localhost:11434/v1");
        viewModel.Model.Should().BeEmpty();
        viewModel.ModelSuggestions.Should().BeEmpty();
        viewModel.ApiKey.Should().BeEmpty();

        viewModel.SelectedProvider = viewModel.ProviderOptions[0];
        viewModel.Model.Should().Be("claude-opus-5-5");
    }

    /// <summary>
    /// Only Claude has suggested models; the compatible provider takes a typed model name, and the change is announced.
    /// </summary>
    [Fact]
    public void HasModelSuggestions_ProviderSwitched_FollowsProvider()
    {
        var viewModel = Create();
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        viewModel.HasModelSuggestions.Should().BeTrue();

        viewModel.SelectedProvider = viewModel.ProviderOptions[1];

        viewModel.HasModelSuggestions.Should().BeFalse();
        changed.Should().Contain(nameof(AiSettingsViewModel.HasModelSuggestions));

        viewModel.SelectedProvider = viewModel.ProviderOptions[0];
        viewModel.HasModelSuggestions.Should().BeTrue();
    }

    /// <summary>
    /// Switching on for a new destination asks first and saves nothing when declined.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SaveCommand_NewDestinationDeclined_SavesNothing()
    {
        var viewModel = Create();
        viewModel.IsEnabled = true;
        viewModel.ApiKey = "key";

        await viewModel.SaveCommand.ExecuteAsync(null);

        _dialogs.Confirmations.Should().ContainSingle().Which.Message.Should().Contain("api.anthropic.com");
        _dispatcher.Sent<SaveAiSettingsCommand>().Should().BeEmpty();
        viewModel.StatusText.Should().BeNull();
    }

    /// <summary>
    /// After agreeing, the values are saved and the typed key is cleared.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SaveCommand_NewDestinationAllowed_Saves()
    {
        _dialogs.ConfirmResult = true;
        var viewModel = Create();
        viewModel.IsEnabled = true;
        viewModel.ApiKey = " key ";
        viewModel.MaxInputCharacters = 20;

        await viewModel.SaveCommand.ExecuteAsync(null);

        _dispatcher.Sent<SaveAiSettingsCommand>().Should().ContainSingle().Which.Should().Match<SaveAiSettingsCommand>(c =>
            c.IsEnabled && c.ApiKey == "key" && c.Model == "claude-opus-5-5"
            && c.MaxInputCharacters == AiConfiguration.MinInputCharacters);
        viewModel.ApiKey.Should().BeEmpty();
        viewModel.StatusText.Should().Be("Saved.");
    }

    /// <summary>
    /// A confirmed destination is not asked about again.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SaveCommand_ConfirmedDestination_DoesNotAsk()
    {
        _settings.SetAi(AiConfiguration.Default with
        {
            IsEnabled = true,
            ConfirmedDestination = "Claude|https://api.anthropic.com",
        });
        _hasKey = true;
        var viewModel = Create();

        await viewModel.SaveCommand.ExecuteAsync(null);

        _dialogs.Confirmations.Should().BeEmpty();
        _dispatcher.Sent<SaveAiSettingsCommand>().Should().ContainSingle().Which.ApiKey.Should().BeNull();
    }

    /// <summary>
    /// With AI switched off the service cannot be saved or tested from the page.
    /// </summary>
    [Fact]
    public void SaveCommand_Disabled_CannotExecute()
    {
        var viewModel = Create();
        viewModel.Endpoint = "nonsense";

        viewModel.SaveCommand.CanExecute(null).Should().BeFalse();
        viewModel.TestCommand.CanExecute(null).Should().BeFalse();
    }

    /// <summary>
    /// Two quick changes are saved one after the other, and a failed save puts back only the switch it changed.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task OptionsSave_FirstFails_PutsBackOnlyThatSwitch()
    {
        var calls = 0;
        var release = new TaskCompletionSource();
        _dispatcher.OnAsync<SetAiOptionsCommand>(async (_, _) =>
        {
            if (calls++ == 0)
            {
                await release.Task;
                throw new IOException("disk full");
            }

            return Unit.Value;
        });
        var viewModel = Create();

        viewModel.IsEnabled = true;
        viewModel.AutoClassifyNewMail = true;
        calls.Should().Be(1, "the second save waits for the first");
        release.SetResult();
        await viewModel.OptionsSave;

        viewModel.IsEnabled.Should().BeFalse();
        viewModel.AutoClassifyNewMail.Should().BeTrue();
        _dispatcher.Sent<SetAiOptionsCommand>().Last().Should().Be(new SetAiOptionsCommand(false, true, true));
    }

    /// <summary>
    /// Switching AI off cancels a connection test that is still running.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task IsEnabled_SwitchedOffDuringTest_CancelsIt()
    {
        _dispatcher.OnAsync<TestAiConnectionCommand>(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Unit.Value;
        });
        var viewModel = Create();
        viewModel.IsEnabled = true;
        viewModel.ApiKey = "key";
        var running = viewModel.TestCommand.ExecuteAsync(null);

        viewModel.IsEnabled = false;
        await running;

        viewModel.StatusText.Should().BeNull();
        viewModel.ErrorText.Should().BeNull();
    }

    /// <summary>
    /// While the question about unsaved settings is open, another way out of the page does not ask again; the Close
    /// button closes only after the user agreed.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ConfirmLeaveAiAsync_QuestionOpen_DoesNotAskTwice()
    {
        var settings = new SettingsViewModel(
            new FakeAppSettings(), TestLocalizer.English(), new FakeRemoteImageRules(), ai: Create(), dialogs: _dialogs);
        var closed = 0;
        settings.CloseRequested += (_, _) => closed++;
        settings.Ai!.Endpoint = "https://example.com";
        _dialogs.ConfirmGate = new TaskCompletionSource<bool>();

        var first = settings.ConfirmLeaveAiAsync();
        (await settings.ConfirmLeaveAiAsync()).Should().BeFalse("a question is already open");
        await settings.CloseCommand.ExecuteAsync(null);
        closed.Should().Be(0);
        _dialogs.Confirmations.Should().ContainSingle();

        _dialogs.ConfirmGate.SetResult(true);
        (await first).Should().BeTrue();
        _dialogs.ConfirmGate = null;
        await settings.CloseCommand.ExecuteAsync(null);
        closed.Should().Be(1);
    }

    /// <summary>
    /// Missing values are shown and nothing is saved.
    /// </summary>
    /// <param name="address">The address.</param>
    /// <param name="model">The model.</param>
    /// <param name="expected">The expected message.</param>
    /// <returns>A task that completes when the test finished.</returns>
    [Theory]
    [InlineData("http://example.com", "m", "Enter an https address, or an http address on this computer.")]
    [InlineData("https://api.anthropic.com", " ", "Enter a model.")]
    [InlineData("https://api.anthropic.com", "m", "Enter the API key for this address.")]
    public async Task SaveCommand_MissingValue_ShowsIt(string address, string model, string expected)
    {
        _dialogs.ConfirmResult = true;
        var viewModel = Create();
        viewModel.IsEnabled = true;
        viewModel.Endpoint = address;
        viewModel.Model = model;

        await viewModel.SaveCommand.ExecuteAsync(null);

        viewModel.ErrorText.Should().Be(expected);
        _dispatcher.Sent<SaveAiSettingsCommand>().Should().BeEmpty();
    }

    /// <summary>
    /// The test button sends the shown values without saving them.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task TestCommand_ValidValues_ReportsSuccess()
    {
        var viewModel = Create();
        viewModel.ApiKey = "key";

        await viewModel.TestCommand.ExecuteAsync(null);

        _dispatcher.Sent<TestAiConnectionCommand>().Should().ContainSingle().Which.ApiKey.Should().Be("key");
        _dispatcher.Sent<SaveAiSettingsCommand>().Should().BeEmpty();
        viewModel.StatusText.Should().Be("The service answered.");
    }

    /// <summary>
    /// A failed test shows the reason.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task TestCommand_Refused_ShowsTheReason()
    {
        _dispatcher.On<TestAiConnectionCommand>(_ => throw new AiException(AiFailure.Unauthorized, 401));
        var viewModel = Create();
        viewModel.ApiKey = "key";

        await viewModel.TestCommand.ExecuteAsync(null);

        viewModel.ErrorText.Should().Be("The service rejected the API key.");
        viewModel.StatusText.Should().BeNull();
    }

    /// <summary>
    /// Closing the window cancels a running test without showing an error.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Detach_TestRunning_CancelsIt()
    {
        _dispatcher.OnAsync<TestAiConnectionCommand>(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Unit.Value;
        });
        var viewModel = Create();
        viewModel.ApiKey = "key";
        var running = viewModel.TestCommand.ExecuteAsync(null);

        viewModel.Detach();
        await running;

        viewModel.ErrorText.Should().BeNull();
        viewModel.StatusText.Should().BeNull();
    }

    /// <summary>
    /// The remove button is offered only for a stored key and removes it.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task RemoveKeyCommand_StoredKey_RemovesIt()
    {
        _hasKey = true;
        var viewModel = Create();
        await viewModel.KeyCheck;
        viewModel.RemoveKeyCommand.CanExecute(null).Should().BeFalse("AI is switched off");
        viewModel.IsEnabled = true;
        viewModel.RemoveKeyCommand.CanExecute(null).Should().BeTrue();

        await viewModel.RemoveKeyCommand.ExecuteAsync(null);

        viewModel.HasStoredKey.Should().BeFalse();
        viewModel.RemoveKeyCommand.CanExecute(null).Should().BeFalse();
        viewModel.KeyPlaceholder.Should().Be("Enter the API key");
    }

    /// <summary>
    /// Saved AI settings are read back, and the file holds the provider by name.
    /// </summary>
    [Fact]
    public void AppSettings_SetAi_IsReadBack()
    {
        var path = Path.Combine(Path.GetTempPath(), $"swiftlet-ai-{Guid.NewGuid():N}.json");
        try
        {
            var value = new AiConfiguration(
                true, AiProvider.OpenAiCompatible, "http://localhost:11434/v1", "llama", 8_000, "x");
            var store = new AppSettings(path);
            var changes = 0;
            store.AiChanged += (_, _) => changes++;

            store.SetAi(value);
            store.SetCloseToTray(false);

            new AppSettings(path).Ai.Should().Be(value);
            File.ReadAllText(path).Should().Contain("\"OpenAiCompatible\"");
            changes.Should().Be(1);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// The automatic classification is stored with the other AI settings, and a file written before it existed reads as
    /// off with label creation allowed.
    /// </summary>
    [Fact]
    public void AppSettings_AutoClassify_IsReadBackAndDefaultsForOldFiles()
    {
        var path = Path.Combine(Path.GetTempPath(), $"swiftlet-ai-{Guid.NewGuid():N}.json");
        try
        {
            var value = AiConfiguration.Default with { AutoClassifyNewMail = true, AutoCreateLabels = false };
            new AppSettings(path).SetAi(value);

            new AppSettings(path).Ai.Should().Be(value);

            File.WriteAllText(
                path,
                """{"ai":{"isEnabled":true,"provider":"Claude","endpoint":"https://api.anthropic.com","model":"m","maxInputCharacters":8000,"confirmedDestination":"x"}}""");
            var old = new AppSettings(path).Ai;
            old.IsEnabled.Should().BeTrue();
            old.AutoClassifyNewMail.Should().BeFalse();
            old.AutoCreateLabels.Should().BeTrue();
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// The automatic classification can only be chosen with AI on, label creation only with the classification on.
    /// </summary>
    [Fact]
    public void AutoClassify_Choices_FollowTheSwitchesAbove()
    {
        var viewModel = Create();
        viewModel.CanChooseAutoClassify.Should().BeFalse();
        viewModel.CanChooseAutoCreateLabels.Should().BeFalse();

        viewModel.IsEnabled = true;
        viewModel.CanChooseAutoClassify.Should().BeTrue();
        viewModel.CanChooseAutoCreateLabels.Should().BeFalse();

        viewModel.AutoClassifyNewMail = true;
        viewModel.CanChooseAutoCreateLabels.Should().BeTrue();
    }

    /// <summary>
    /// Saved automatic settings are shown again, and switching them on needs no question beyond the destination.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SaveCommand_AutoClassify_IsSavedWithoutFurtherQuestion()
    {
        _settings.SetAi(AiConfiguration.Default with
        {
            IsEnabled = true,
            ConfirmedDestination = "Claude|https://api.anthropic.com",
            AutoCreateLabels = false,
        });
        var viewModel = Create();
        viewModel.AutoCreateLabels.Should().BeFalse();
        viewModel.AutoClassifyNewMail = true;
        viewModel.AutoCreateLabels = true;
        viewModel.ApiKey = "key";

        await viewModel.SaveCommand.ExecuteAsync(null);

        _dialogs.Confirmations.Should().BeEmpty("the destination was agreed to before and ticking the box is the agreement");
        _dispatcher.Sent<SaveAiSettingsCommand>().Should().ContainSingle().Which.Should().Match<SaveAiSettingsCommand>(c =>
            c.AutoClassifyNewMail && c.AutoCreateLabels);
    }

    /// <summary>
    /// Missing or unusable stored values leave AI switched off without losing the other settings.
    /// </summary>
    /// <param name="stored">The stored member.</param>
    [Theory]
    [InlineData("")]
    [InlineData(",\"ai\":\"text\"")]
    [InlineData(",\"ai\":{\"isEnabled\":true,\"provider\":\"Other\"}")]
    [InlineData(",\"ai\":{\"isEnabled\":true,\"provider\":7,\"endpoint\":\"https://a\",\"model\":\"m\"}")]
    [InlineData(",\"ai\":{\"isEnabled\":true}")]
    public void AppSettings_UnusableAi_UsesTheDefault(string stored)
    {
        var path = Path.Combine(Path.GetTempPath(), $"swiftlet-ai-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, "{\"closeToTray\":false" + stored + "}");

            var store = new AppSettings(path);

            store.Ai.Should().Be(AiConfiguration.Default);
            store.CloseToTray.Should().BeFalse();
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Ticking a switch saves it at once, without the service settings, and the constructor saves nothing.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task IsEnabled_Changed_SavesTheSwitchesAtOnce()
    {
        var viewModel = Create();
        _dispatcher.Sent<SetAiOptionsCommand>().Should().BeEmpty();

        viewModel.IsEnabled = true;
        await viewModel.OptionsSave;
        viewModel.AutoClassifyNewMail = true;
        await viewModel.OptionsSave;

        _dispatcher.Sent<SetAiOptionsCommand>().Should().HaveCount(2);
        _dispatcher.Sent<SetAiOptionsCommand>().Last().Should().Be(new SetAiOptionsCommand(true, true, true));
        _dispatcher.Sent<SaveAiSettingsCommand>().Should().BeEmpty();
    }

    /// <summary>
    /// A switch whose save failed goes back to the stored value and the problem is shown.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task IsEnabled_SaveFails_PutsTheSwitchBack()
    {
        _dispatcher.On<SetAiOptionsCommand>(_ => throw new IOException("disk full"));
        var viewModel = Create();

        viewModel.IsEnabled = true;
        await viewModel.OptionsSave;

        viewModel.IsEnabled.Should().BeFalse();
        viewModel.ErrorText.Should().Contain("disk full");
        _dispatcher.Sent<SetAiOptionsCommand>().Should().ContainSingle("putting the switch back is not a new change");
    }

    /// <summary>
    /// The service settings and their buttons are available only while AI is switched on.
    /// </summary>
    [Fact]
    public void CanEditService_FollowsIsEnabled()
    {
        var viewModel = Create();
        viewModel.CanEditService.Should().BeFalse();
        viewModel.SaveCommand.CanExecute(null).Should().BeFalse();
        viewModel.TestCommand.CanExecute(null).Should().BeFalse();

        viewModel.IsEnabled = true;

        viewModel.CanEditService.Should().BeTrue();
        viewModel.SaveCommand.CanExecute(null).Should().BeTrue();
        viewModel.TestCommand.CanExecute(null).Should().BeTrue();
    }

    /// <summary>
    /// Editing a service value is an unsaved change; saving or discarding clears it.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task HasUnsavedChanges_EditSaveDiscard_Follows()
    {
        _dialogs.ConfirmResult = true;
        var viewModel = Create();
        viewModel.HasUnsavedChanges.Should().BeFalse("nothing was edited");
        viewModel.IsEnabled = true;
        viewModel.HasUnsavedChanges.Should().BeFalse("the switches are saved on their own");

        viewModel.Endpoint = "https://example.com";
        viewModel.HasUnsavedChanges.Should().BeTrue();
        viewModel.DiscardChanges();
        viewModel.HasUnsavedChanges.Should().BeFalse();
        viewModel.Endpoint.Should().Be("https://api.anthropic.com");

        viewModel.ApiKey = "key";
        viewModel.HasUnsavedChanges.Should().BeTrue();
        await viewModel.SaveCommand.ExecuteAsync(null);
        viewModel.HasUnsavedChanges.Should().BeFalse();
    }

    /// <summary>
    /// Leaving the AI page asks only while service settings are unsaved; agreeing drops them, declining keeps them.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task ConfirmLeaveAiAsync_UnsavedChanges_AsksAndDiscardsOnlyWhenAgreed()
    {
        var settings = new SettingsViewModel(
            new FakeAppSettings(), TestLocalizer.English(), new FakeRemoteImageRules(), ai: Create(), dialogs: _dialogs);
        (await settings.ConfirmLeaveAiAsync()).Should().BeTrue("nothing is unsaved");
        _dialogs.Confirmations.Should().BeEmpty();

        settings.Ai!.Endpoint = "https://example.com";
        _dialogs.ConfirmResult = false;
        (await settings.ConfirmLeaveAiAsync()).Should().BeFalse();
        settings.Ai.Endpoint.Should().Be("https://example.com");

        _dialogs.ConfirmResult = true;
        (await settings.ConfirmLeaveAiAsync()).Should().BeTrue();
        settings.Ai.Endpoint.Should().Be("https://api.anthropic.com");
        _dialogs.Confirmations.Should().HaveCount(2);
    }

    /// <summary>
    /// Creates the view model in English.
    /// </summary>
    /// <returns>The view model.</returns>
    private AiSettingsViewModel Create()
    {
        return new AiSettingsViewModel(_settings, _dispatcher, _dialogs, TestLocalizer.English());
    }
}
