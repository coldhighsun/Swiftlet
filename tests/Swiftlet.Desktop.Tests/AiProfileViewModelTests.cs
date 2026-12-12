using AwesomeAssertions;
using Mediator;
using Swiftlet.Application.Ai;
using Swiftlet.Desktop.ViewModels.Settings;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests <see cref="AiProfileViewModel"/>, the dialog of one AI service.
/// </summary>
public sealed class AiProfileViewModelTests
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
    /// How often the dialog asked to close.
    /// </summary>
    private int _closed;

    /// <summary>
    /// Initializes a new instance of the <see cref="AiProfileViewModelTests"/> class.
    /// </summary>
    public AiProfileViewModelTests()
    {
        _dispatcher.On<HasAiKeyQuery>(_ => _hasKey);
        _dispatcher.On<SaveAiProfileCommand>(_ => Unit.Value);
        _dispatcher.On<TestAiConnectionCommand>(_ => Unit.Value);
    }

    /// <summary>
    /// A new service starts as Claude with the default model and limit.
    /// </summary>
    [Fact]
    public void Constructor_NewService_ShowsClaudeDefaults()
    {
        var viewModel = Create();

        viewModel.Title.Should().Be("Add AI service");
        viewModel.Name.Should().BeEmpty();
        viewModel.Endpoint.Should().Be("https://api.anthropic.com");
        viewModel.Model.Should().Be("claude-opus-5-5");
        viewModel.ModelSuggestions.Should().Equal(AiModels.Claude);
        viewModel.MaxInputCharacters.Should().Be(AiConfiguration.DefaultMaxInputCharacters);
        viewModel.HasUnsavedChanges.Should().BeFalse();
    }

    /// <summary>
    /// An existing service is shown with its values.
    /// </summary>
    [Fact]
    public void Constructor_SavedService_ShowsItsValues()
    {
        var profile = Save("Local", AiProvider.OpenAiCompatible, "http://localhost:11434/v1", "llama");

        var viewModel = Create(profile.Id);

        viewModel.Title.Should().Be("Edit AI service");
        viewModel.Name.Should().Be("Local");
        viewModel.Endpoint.Should().Be("http://localhost:11434/v1");
        viewModel.Model.Should().Be("llama");
        viewModel.HasModelSuggestions.Should().BeFalse();
        viewModel.HasUnsavedChanges.Should().BeFalse();
    }

    /// <summary>
    /// Selecting another provider shows its suggestions and drops the typed key.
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
    /// A new destination is asked about first, and nothing is sent when declined.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SaveCommand_NewDestinationDeclined_SendsNothing()
    {
        var viewModel = Filled();

        await viewModel.SaveCommand.ExecuteAsync(null);

        _dialogs.Confirmations.Should().ContainSingle().Which.Message.Should().Contain("api.anthropic.com");
        _dispatcher.Sent<SaveAiProfileCommand>().Should().BeEmpty();
        viewModel.IsSaved.Should().BeFalse();
        _closed.Should().Be(0);
    }

    /// <summary>
    /// After agreeing, the values are tested and saved in one step and the dialog closes.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SaveCommand_Allowed_SavesAndCloses()
    {
        _dialogs.ConfirmResult = true;
        var viewModel = Filled();
        viewModel.Name = " Main ";
        viewModel.ApiKey = " key ";
        viewModel.MaxInputCharacters = 20;

        await viewModel.SaveCommand.ExecuteAsync(null);

        _dispatcher.Sent<SaveAiProfileCommand>().Should().ContainSingle().Which.Should().Match<SaveAiProfileCommand>(c =>
            c.Name == "Main" && c.ApiKey == "key" && c.Model == "claude-opus-5-5"
            && c.MaxInputCharacters == AiConfiguration.MinInputCharacters);
        viewModel.IsSaved.Should().BeTrue();
        _closed.Should().Be(1);
    }

    /// <summary>
    /// A new service translates in standard parts, a saved one shows its own size.
    /// </summary>
    [Fact]
    public void Constructor_TranslationSegment_ShowsTheSavedOne()
    {
        var profile = Save("Local", AiProvider.OpenAiCompatible, "http://localhost:11434/v1", "llama");
        _settings.SetAi(_settings.Ai with { Profiles = [profile with { TranslationSegment = AiTranslationSegment.Large }] });

        Create().SelectedSegment.Code.Should().Be(nameof(AiTranslationSegment.Standard));
        var edited = Create(profile.Id);

        edited.SelectedSegment.Code.Should().Be(nameof(AiTranslationSegment.Large));
        edited.SegmentOptions.Select(o => o.Code).Should().Equal("Small", "Standard", "Large");
        edited.HasUnsavedChanges.Should().BeFalse();
    }

    /// <summary>
    /// Another size is an unsaved change and is saved with the service.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SaveCommand_OtherTranslationSegment_SavesIt()
    {
        _dialogs.ConfirmResult = true;
        var viewModel = Create();
        viewModel.SelectedSegment = viewModel.SegmentOptions[0];
        viewModel.HasUnsavedChanges.Should().BeTrue();
        viewModel.Name = "Main";
        viewModel.ApiKey = "key";

        await viewModel.SaveCommand.ExecuteAsync(null);

        _dispatcher.Sent<SaveAiProfileCommand>().Should().ContainSingle().Which.TranslationSegment
            .Should().Be(AiTranslationSegment.Small);
    }

    /// <summary>
    /// A destination a saved service already uses is not asked about again.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SaveCommand_DestinationInUse_DoesNotAsk()
    {
        Save("Other", AiProvider.Claude, "https://api.anthropic.com", "m");
        var viewModel = Filled();

        await viewModel.SaveCommand.ExecuteAsync(null);

        _dialogs.Confirmations.Should().BeEmpty();
        viewModel.IsSaved.Should().BeTrue();
    }

    /// <summary>
    /// Agreeing for a test is remembered for the save that follows.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task TestCommand_ThenSave_AsksOnce()
    {
        _dialogs.ConfirmResult = true;
        var viewModel = Filled();

        await viewModel.TestCommand.ExecuteAsync(null);
        viewModel.StatusText.Should().Be("The service answered.");
        viewModel.IsSaved.Should().BeFalse();
        await viewModel.SaveCommand.ExecuteAsync(null);

        _dialogs.Confirmations.Should().ContainSingle();
        viewModel.IsSaved.Should().BeTrue();
    }

    /// <summary>
    /// A service that fails its test is not saved and the dialog stays with the reason.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SaveCommand_TestFails_StaysOpenAndShowsTheReason()
    {
        _dialogs.ConfirmResult = true;
        _dispatcher.On<SaveAiProfileCommand>(
            _ => throw new AiException(AiFailure.Unauthorized, 401) { Detail = "key expired" });
        var viewModel = Filled();

        await viewModel.SaveCommand.ExecuteAsync(null);

        viewModel.ErrorText.Should().Be("The service rejected the API key.\nHTTP 401: key expired");
        viewModel.StatusText.Should().BeNull();
        viewModel.ApiKey.Should().Be("key", "the user can correct the other values and try again");
        viewModel.IsSaved.Should().BeFalse();
        _closed.Should().Be(0);
    }

    /// <summary>
    /// Missing values are shown and nothing is saved.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <param name="address">The address.</param>
    /// <param name="model">The model.</param>
    /// <param name="expected">The expected message.</param>
    /// <returns>A task that completes when the test finished.</returns>
    [Theory]
    [InlineData(" ", "https://api.anthropic.com", "m", "Enter a name.")]
    [InlineData("TAKEN", "https://api.anthropic.com", "m", "Another service already has this name.")]
    [InlineData("n", "http://example.com", "m", "Enter an https address, or an http address on this computer.")]
    [InlineData("n", "https://api.anthropic.com", " ", "Enter a model.")]
    [InlineData("n", "https://api.anthropic.com", "m", "Enter the API key for this address.")]
    public async Task SaveCommand_MissingValue_ShowsIt(string name, string address, string model, string expected)
    {
        _dialogs.ConfirmResult = true;
        Save("Taken", AiProvider.Claude, "https://api.anthropic.com", "m");
        var viewModel = Create();
        viewModel.Name = name;
        viewModel.Endpoint = address;
        viewModel.Model = model;

        await viewModel.SaveCommand.ExecuteAsync(null);

        viewModel.ErrorText.Should().Be(expected);
        _dispatcher.Sent<SaveAiProfileCommand>().Should().BeEmpty();
    }

    /// <summary>
    /// Closing the dialog cancels a running test without showing an error, and only one check runs at a time.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Detach_TestRunning_CancelsIt()
    {
        _dialogs.ConfirmResult = true;
        _dispatcher.OnAsync<TestAiConnectionCommand>(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Unit.Value;
        });
        var viewModel = Filled();
        var running = viewModel.TestCommand.ExecuteAsync(null);
        viewModel.IsIdle.Should().BeFalse();
        viewModel.SaveCommand.CanExecute(null).Should().BeFalse();

        viewModel.Detach();
        await running;

        viewModel.ErrorText.Should().BeNull();
        viewModel.StatusText.Should().BeNull();
        viewModel.IsIdle.Should().BeTrue();
    }

    /// <summary>
    /// Cancelling stops a running save before the user answers, so it cannot succeed behind the question.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task CancelCommand_WhileSaving_StopsTheSaveBeforeAsking()
    {
        _dialogs.ConfirmResult = true;
        var cancelled = false;
        _dispatcher.OnAsync<SaveAiProfileCommand>(async (_, token) =>
        {
            token.Register(() => cancelled = true);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Unit.Value;
        });
        var viewModel = Filled();
        var saving = viewModel.SaveCommand.ExecuteAsync(null);
        _dialogs.ConfirmGate = new TaskCompletionSource<bool>();

        var closing = viewModel.CancelCommand.ExecuteAsync(null);

        cancelled.Should().BeTrue();
        await saving;
        viewModel.IsSaved.Should().BeFalse();
        _dialogs.ConfirmGate.SetResult(false);
        await closing;
        _closed.Should().Be(0);
        viewModel.IsIdle.Should().BeTrue();
    }

    /// <summary>
    /// Closing with unsaved changes asks, only once at a time, and closes only after agreeing.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task CancelCommand_UnsavedChanges_ClosesOnlyWhenAgreed()
    {
        var viewModel = Filled();
        _dialogs.ConfirmGate = new TaskCompletionSource<bool>();

        var first = viewModel.CancelCommand.ExecuteAsync(null);
        var second = viewModel.CancelCommand.ExecuteAsync(null);
        _dialogs.Confirmations.Should().ContainSingle();
        _dialogs.ConfirmGate.SetResult(false);
        await Task.WhenAll(first, second);
        _closed.Should().Be(0);

        _dialogs.ConfirmGate = null;
        _dialogs.ConfirmResult = true;
        await viewModel.CancelCommand.ExecuteAsync(null);
        _closed.Should().Be(1);
    }

    /// <summary>
    /// Closing an untouched dialog asks nothing.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task CancelCommand_Untouched_ClosesAtOnce()
    {
        var viewModel = Create();

        await viewModel.CancelCommand.ExecuteAsync(null);

        _dialogs.Confirmations.Should().BeEmpty();
        _closed.Should().Be(1);
    }

    /// <summary>
    /// A stored key is announced in the key box and a Claude service can be saved without typing it again.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task SaveCommand_StoredKey_NeedsNoTypedKey()
    {
        _hasKey = true;
        var profile = Save("Main", AiProvider.Claude, "https://api.anthropic.com", "m");
        var viewModel = Create(profile.Id);
        await viewModel.KeyCheck;
        viewModel.KeyPlaceholder.Should().Be("A key is saved; leave empty to keep it");

        await viewModel.SaveCommand.ExecuteAsync(null);

        _dispatcher.Sent<SaveAiProfileCommand>().Should().ContainSingle().Which.Should().Match<SaveAiProfileCommand>(c =>
            c.Id == profile.Id && c.ApiKey == null);
    }

    /// <summary>
    /// Adds a ready service to the settings.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <param name="provider">The provider.</param>
    /// <param name="endpoint">The address.</param>
    /// <param name="model">The model.</param>
    /// <returns>The service.</returns>
    private AiProfile Save(string name, AiProvider provider, string endpoint, string model)
    {
        var profile = new AiProfile(
            Guid.NewGuid(), name, provider, endpoint, model, 12_000, AiEndpoint.Destination(provider, new Uri(endpoint)));
        _settings.SetAi(_settings.Ai with { Profiles = [.. _settings.Ai.Profiles, profile] });
        return profile;
    }

    /// <summary>
    /// Creates the dialog in English.
    /// </summary>
    /// <param name="id">The service to edit, or <see langword="null"/>.</param>
    /// <returns>The view model.</returns>
    private AiProfileViewModel Create(Guid? id = null)
    {
        var viewModel = new AiProfileViewModel(_settings, _dispatcher, _dialogs, TestLocalizer.English(), id);
        viewModel.CloseRequested += (_, _) => _closed++;
        return viewModel;
    }

    /// <summary>
    /// Creates a dialog for a new service with a name and a key filled in.
    /// </summary>
    /// <returns>The view model.</returns>
    private AiProfileViewModel Filled()
    {
        var viewModel = Create();
        viewModel.Name = "Main";
        viewModel.ApiKey = "key";
        return viewModel;
    }
}
