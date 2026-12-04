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
        _dispatcher.On<EnableAiCommand>(_ => Unit.Value);
        _dispatcher.On<DisableAiCommand>(_ => Unit.Value);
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

        viewModel.IsActive.Should().BeFalse();
        viewModel.StatusTitle.Should().Be("AI is off");
        viewModel.PrimaryActionText.Should().Be("Test and turn on");
        viewModel.ShowPrimaryAction.Should().BeTrue();
        viewModel.ShowRetest.Should().BeFalse();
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
    /// Switching on for a new destination asks first, and neither tests nor saves anything when declined.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task EnableCommand_NewDestinationDeclined_TestsAndSavesNothing()
    {
        var viewModel = Create();
        viewModel.ApiKey = "key";

        await viewModel.EnableCommand.ExecuteAsync(null);

        _dialogs.Confirmations.Should().ContainSingle().Which.Message.Should().Contain("api.anthropic.com");
        _dispatcher.Sent<EnableAiCommand>().Should().BeEmpty();
        viewModel.IsActive.Should().BeFalse();
        viewModel.StatusText.Should().BeNull();
    }

    /// <summary>
    /// After agreeing, the values are tested and saved in one step, the typed key is cleared and AI shows as on.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task EnableCommand_NewDestinationAllowed_EnablesAi()
    {
        _dialogs.ConfirmResult = true;
        var viewModel = Create();
        viewModel.ApiKey = " key ";
        viewModel.MaxInputCharacters = 20;

        await viewModel.EnableCommand.ExecuteAsync(null);

        _dispatcher.Sent<EnableAiCommand>().Should().ContainSingle().Which.Should().Match<EnableAiCommand>(c =>
            c.ApiKey == "key" && c.Model == "claude-opus-5-5" && c.MaxInputCharacters == AiConfiguration.MinInputCharacters);
        viewModel.IsActive.Should().BeTrue();
        viewModel.StatusTitle.Should().Be("AI is on");
        viewModel.ActiveSummary.Should().Be("api.anthropic.com · claude-opus-5-5");
        viewModel.ApiKey.Should().BeEmpty();
        viewModel.StatusText.Should().Be("The service answered. AI is on.");
        viewModel.ShowPrimaryAction.Should().BeFalse("nothing was changed since");
        viewModel.ShowRetest.Should().BeTrue();
        viewModel.CanChooseAutoClassify.Should().BeTrue();
    }

    /// <summary>
    /// A service that fails its test leaves AI off and shows why.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task EnableCommand_TestFails_StaysOffAndShowsTheReason()
    {
        _dialogs.ConfirmResult = true;
        _dispatcher.On<EnableAiCommand>(_ => throw new AiException(AiFailure.Unauthorized, 401));
        var viewModel = Create();
        viewModel.ApiKey = "key";

        await viewModel.EnableCommand.ExecuteAsync(null);

        viewModel.IsActive.Should().BeFalse();
        viewModel.ErrorText.Should().Be("The service rejected the API key.");
        viewModel.StatusText.Should().BeNull();
        viewModel.ApiKey.Should().Be("key", "the user can correct the other values and try again");
        viewModel.CanChooseAutoClassify.Should().BeFalse();
    }

    /// <summary>
    /// A confirmed destination is not asked about again.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task EnableCommand_ConfirmedDestination_DoesNotAsk()
    {
        _settings.SetAi(AiConfiguration.Default with { ConfirmedDestination = "Claude|https://api.anthropic.com" });
        _hasKey = true;
        var viewModel = Create();

        await viewModel.EnableCommand.ExecuteAsync(null);

        _dialogs.Confirmations.Should().BeEmpty();
        _dispatcher.Sent<EnableAiCommand>().Should().ContainSingle().Which.ApiKey.Should().BeNull();
        viewModel.IsActive.Should().BeTrue();
    }

    /// <summary>
    /// Settings that are switched on and agreed to start as active; switched on without agreement they do not.
    /// </summary>
    [Fact]
    public void Constructor_SavedSettings_ActiveOnlyWhenReady()
    {
        _settings.SetAi(AiConfiguration.Default with { IsEnabled = true });
        Create().IsActive.Should().BeFalse("nobody agreed to this destination");

        _settings.SetAi(AiConfiguration.Default with { IsEnabled = true, ConfirmedDestination = "Claude|https://api.anthropic.com" });
        Create().IsActive.Should().BeTrue();
    }

    /// <summary>
    /// A failed test of changes keeps AI on with the saved service, and the changes stay in the form.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task EnableCommand_ChangesFailTest_KeepsAiOn()
    {
        var viewModel = CreateActive();
        viewModel.Model = "claude-sonnet-5-5";
        viewModel.ShowPendingNotice.Should().BeTrue();
        viewModel.PrimaryActionText.Should().Be("Test and save changes");
        viewModel.ShowRetest.Should().BeFalse();
        _dispatcher.On<EnableAiCommand>(_ => throw new AiException(AiFailure.Unavailable, null));

        await viewModel.EnableCommand.ExecuteAsync(null);

        viewModel.IsActive.Should().BeTrue();
        viewModel.ActiveSummary.Should().EndWith("claude-opus-5-5");
        viewModel.HasUnsavedChanges.Should().BeTrue();
        viewModel.ErrorText.Should().NotBeNullOrEmpty();
    }

    /// <summary>
    /// Changes that pass the test replace the service in use.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task EnableCommand_ChangesPassTest_ReplaceTheServiceInUse()
    {
        var viewModel = CreateActive();
        viewModel.Model = "claude-sonnet-5-5";

        await viewModel.EnableCommand.ExecuteAsync(null);

        viewModel.ActiveSummary.Should().EndWith("claude-sonnet-5-5");
        viewModel.HasUnsavedChanges.Should().BeFalse();
        viewModel.ShowPendingNotice.Should().BeFalse();
        viewModel.ShowRetest.Should().BeTrue();
    }

    /// <summary>
    /// Turning AI off keeps the service and the agreement, so turning it on again needs only a test.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task DisableCommand_Active_TurnsOffWithoutForgettingTheService()
    {
        var viewModel = CreateActive();

        await viewModel.DisableCommand.ExecuteAsync(null);

        _dispatcher.Sent<DisableAiCommand>().Should().ContainSingle();
        viewModel.IsActive.Should().BeFalse();
        viewModel.CanChooseAutoClassify.Should().BeFalse();
        viewModel.Endpoint.Should().Be("https://api.anthropic.com");
        viewModel.ShowPrimaryAction.Should().BeTrue();
        viewModel.StatusText.Should().Be("AI is off.");
    }

    /// <summary>
    /// A failed switch-off keeps AI on and shows the problem.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task DisableCommand_SaveFails_StaysOn()
    {
        var viewModel = CreateActive();
        _dispatcher.On<DisableAiCommand>(_ => throw new IOException("disk full"));

        await viewModel.DisableCommand.ExecuteAsync(null);

        viewModel.IsActive.Should().BeTrue();
        viewModel.ErrorText.Should().Contain("disk full");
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

        viewModel.AutoClassifyNewMail = true;
        viewModel.AutoCreateLabels = false;
        calls.Should().Be(1, "the second save waits for the first");
        release.SetResult();
        await viewModel.OptionsSave;

        viewModel.AutoClassifyNewMail.Should().BeFalse();
        viewModel.AutoCreateLabels.Should().BeFalse();
        _dispatcher.Sent<SetAiOptionsCommand>().Last().Should().Be(new SetAiOptionsCommand(false, false));
    }

    /// <summary>
    /// Turning AI off cancels a connection test that is still running.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task DisableCommand_DuringTest_CancelsIt()
    {
        _dispatcher.OnAsync<TestAiConnectionCommand>(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Unit.Value;
        });
        var viewModel = CreateActive();
        var running = viewModel.TestCommand.ExecuteAsync(null);

        await viewModel.DisableCommand.ExecuteAsync(null);
        await running;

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
    public async Task EnableCommand_MissingValue_ShowsIt(string address, string model, string expected)
    {
        _dialogs.ConfirmResult = true;
        var viewModel = Create();
        viewModel.Endpoint = address;
        viewModel.Model = model;

        await viewModel.EnableCommand.ExecuteAsync(null);

        viewModel.ErrorText.Should().Be(expected);
        _dispatcher.Sent<EnableAiCommand>().Should().BeEmpty();
        viewModel.IsActive.Should().BeFalse();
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
        _dispatcher.Sent<EnableAiCommand>().Should().BeEmpty();
        viewModel.IsActive.Should().BeFalse("a test alone never switches AI on");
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
    public async Task AutoClassify_Choices_FollowTheSwitchesAbove()
    {
        var viewModel = Create();
        viewModel.CanChooseAutoClassify.Should().BeFalse();
        viewModel.CanChooseAutoCreateLabels.Should().BeFalse();

        _dialogs.ConfirmResult = true;
        viewModel.ApiKey = "key";
        await viewModel.EnableCommand.ExecuteAsync(null);
        viewModel.CanChooseAutoClassify.Should().BeTrue();
        viewModel.CanChooseAutoCreateLabels.Should().BeFalse();

        viewModel.AutoClassifyNewMail = true;
        viewModel.CanChooseAutoCreateLabels.Should().BeTrue();
    }

    /// <summary>
    /// Saved automatic settings are shown again, and switching them on needs no question.
    /// </summary>
    [Fact]
    public void Constructor_SavedAutoSettings_AreShown()
    {
        _settings.SetAi(AiConfiguration.Default with { AutoClassifyNewMail = true, AutoCreateLabels = false });

        var viewModel = Create();

        viewModel.AutoClassifyNewMail.Should().BeTrue();
        viewModel.AutoCreateLabels.Should().BeFalse();
        _dialogs.Confirmations.Should().BeEmpty();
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
    /// Ticking a switch saves it at once, without the service settings or the state of AI, and the constructor saves
    /// nothing.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task AutoClassifyNewMail_Changed_SavesTheSwitchesAtOnce()
    {
        var viewModel = Create();
        _dispatcher.Sent<SetAiOptionsCommand>().Should().BeEmpty();

        viewModel.AutoClassifyNewMail = true;
        await viewModel.OptionsSave;

        _dispatcher.Sent<SetAiOptionsCommand>().Should().ContainSingle().Which.Should().Be(new SetAiOptionsCommand(true, true));
        _dispatcher.Sent<EnableAiCommand>().Should().BeEmpty();
    }

    /// <summary>
    /// A switch whose save failed goes back to the stored value and the problem is shown.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task AutoClassifyNewMail_SaveFails_PutsTheSwitchBack()
    {
        _dispatcher.On<SetAiOptionsCommand>(_ => throw new IOException("disk full"));
        var viewModel = Create();

        viewModel.AutoClassifyNewMail = true;
        await viewModel.OptionsSave;

        viewModel.AutoClassifyNewMail.Should().BeFalse();
        viewModel.ErrorText.Should().Contain("disk full");
        _dispatcher.Sent<SetAiOptionsCommand>().Should().ContainSingle("putting the switch back is not a new change");
    }

    /// <summary>
    /// The service settings stay editable while AI is off, and a stored key can be removed.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task RemoveKeyCommand_ServiceInUse_TurnsAiOff()
    {
        _hasKey = true;
        var viewModel = CreateActive();
        await viewModel.KeyCheck;

        await viewModel.RemoveKeyCommand.ExecuteAsync(null);

        _dispatcher.Sent<DisableAiCommand>().Should().ContainSingle();
        viewModel.IsActive.Should().BeFalse("the service in use cannot work without its key");
        viewModel.HasStoredKey.Should().BeFalse();
    }

    /// <summary>
    /// The key belongs to the service in use even when the address is typed differently (case, trailing slash), so
    /// removing it turns AI off.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task RemoveKeyCommand_SameDestinationTypedDifferently_TurnsAiOff()
    {
        var viewModel = CreateActive();
        viewModel.Endpoint = "https://API.Anthropic.com/";
        await viewModel.KeyCheck;
        viewModel.HasStoredKey.Should().BeTrue("the key is bound to the destination, not to the typed text");

        await viewModel.RemoveKeyCommand.ExecuteAsync(null);

        _dispatcher.Sent<DisableAiCommand>().Should().ContainSingle();
        viewModel.IsActive.Should().BeFalse();
    }

    /// <summary>
    /// Turning AI off while "test and save" is running waits for it, so the finished save cannot switch AI back on, and
    /// the message about turning off stays.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task DisableCommand_DuringEnable_CancelsItAndEndsOff()
    {
        var started = new TaskCompletionSource();
        _dispatcher.OnAsync<EnableAiCommand>(async (_, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Unit.Value;
        });
        var viewModel = CreateActive();
        viewModel.Model = "claude-sonnet-5-5";
        var running = viewModel.EnableCommand.ExecuteAsync(null);
        await started.Task;

        await viewModel.DisableCommand.ExecuteAsync(null);
        await running;

        viewModel.IsActive.Should().BeFalse();
        viewModel.StatusText.Should().Be("AI is off.");
        viewModel.ActiveSummary.Should().BeEmpty();
    }

    /// <summary>
    /// What the user types while the service is being tested is kept.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task EnableCommand_UserTypesDuringTest_KeepsTheNewInput()
    {
        _dialogs.ConfirmResult = true;
        var viewModel = Create();
        viewModel.ApiKey = "first";
        _dispatcher.OnAsync<EnableAiCommand>((_, _) =>
        {
            viewModel.ApiKey = "second";
            viewModel.MaxInputCharacters = 5000;
            return Task.FromResult<object?>(Unit.Value);
        });

        await viewModel.EnableCommand.ExecuteAsync(null);

        viewModel.IsActive.Should().BeTrue();
        viewModel.ApiKey.Should().Be("second");
        viewModel.MaxInputCharacters.Should().Be(5000);
        viewModel.HasUnsavedChanges.Should().BeTrue("the newer values were not tested");
    }

    /// <summary>
    /// A test and a "test and turn on" never run at the same time.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task EnableCommand_Running_BlocksTheTestCommand()
    {
        _dialogs.ConfirmResult = true;
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        _dispatcher.OnAsync<EnableAiCommand>(async (_, _) =>
        {
            started.SetResult();
            await release.Task;
            return Unit.Value;
        });
        var viewModel = Create();
        viewModel.ApiKey = "key";
        var running = viewModel.EnableCommand.ExecuteAsync(null);
        await started.Task;

        viewModel.TestCommand.CanExecute(null).Should().BeFalse();
        release.SetResult();
        await running;

        viewModel.TestCommand.CanExecute(null).Should().BeTrue();
    }

    /// <summary>
    /// Editing a service value is an unsaved change; enabling or discarding clears it.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task HasUnsavedChanges_EditEnableDiscard_Follows()
    {
        _dialogs.ConfirmResult = true;
        var viewModel = Create();
        viewModel.HasUnsavedChanges.Should().BeFalse("nothing was edited");

        viewModel.Endpoint = "https://example.com";
        viewModel.HasUnsavedChanges.Should().BeTrue();
        viewModel.DiscardChanges();
        viewModel.HasUnsavedChanges.Should().BeFalse();
        viewModel.Endpoint.Should().Be("https://api.anthropic.com");

        viewModel.ApiKey = "key";
        viewModel.HasUnsavedChanges.Should().BeTrue();
        await viewModel.EnableCommand.ExecuteAsync(null);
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

    /// <summary>
    /// Creates the view model over settings that are on, agreed to and complete.
    /// </summary>
    /// <returns>The view model.</returns>
    private AiSettingsViewModel CreateActive()
    {
        _settings.SetAi(AiConfiguration.Default with
        {
            IsEnabled = true,
            ConfirmedDestination = "Claude|https://api.anthropic.com",
        });
        _hasKey = true;
        return Create();
    }
}
