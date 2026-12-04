using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Swiftlet.Application.Ai;
using Swiftlet.Desktop.Formatting;
using Swiftlet.Desktop.Localization;
using Swiftlet.Desktop.Services;

namespace Swiftlet.Desktop.ViewModels.Settings;

/// <summary>
/// The view model of the AI page of the settings window. AI is enabled only through a successful connection test: the
/// service is tested with the values shown, and only then are they saved and AI switched on. Sending mail content to a
/// new destination also needs the user's agreement first.
/// </summary>
public sealed partial class AiSettingsViewModel : ObservableObject
{
    /// <summary>
    /// The settings store, read for the saved values.
    /// </summary>
    private readonly IAiSettings _settings;

    /// <summary>
    /// The request dispatcher.
    /// </summary>
    private readonly IRequestDispatcher _dispatcher;

    /// <summary>
    /// The dialog service.
    /// </summary>
    private readonly IDialogService _dialogs;

    /// <summary>
    /// The localizer.
    /// </summary>
    private readonly ILocalizer _localizer;

    /// <summary>
    /// Whether values are being put in place by this view model itself, so that they are not saved as a user's change.
    /// </summary>
    private bool _loading = true;

    /// <summary>
    /// The two automatic classification switches as they were last saved.
    /// </summary>
    private (bool AutoClassify, bool AutoCreateLabels) _savedOptions;

    /// <summary>
    /// The service values as they were last saved or loaded; what the form is compared with.
    /// </summary>
    private (string Provider, string Endpoint, string Model, decimal Limit) _baseline;

    /// <summary>
    /// The provider, address and model that are in use while AI is active; shown in the status card.
    /// </summary>
    private (string Provider, string Endpoint, string Model) _active;

    /// <summary>
    /// The destination (see <see cref="AiEndpoint.Destination"/>) of the service in use while AI is active. Keys are bound
    /// to destinations, so this is what decides whether a key belongs to the service in use, not the typed text.
    /// </summary>
    private string? _activeDestination;

    /// <summary>
    /// Initializes a new instance of the <see cref="AiSettingsViewModel"/> class with the saved settings.
    /// </summary>
    /// <param name="settings">The settings store.</param>
    /// <param name="dispatcher">The request dispatcher.</param>
    /// <param name="dialogs">The dialog service.</param>
    /// <param name="localizer">The localizer.</param>
    public AiSettingsViewModel(
        IAiSettings settings,
        IRequestDispatcher dispatcher,
        IDialogService dialogs,
        ILocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _dispatcher = dispatcher;
        _dialogs = dialogs;
        _localizer = localizer;
        ProviderOptions =
        [
            new ChoiceOptionViewModel(nameof(AiProvider.Claude), () => localizer["Ai_ProviderClaude"]),
            new ChoiceOptionViewModel(nameof(AiProvider.OpenAiCompatible), () => localizer["Ai_ProviderOpenAi"]),
        ];

        var saved = settings.Ai;
        IsActive = saved.IsReady;
        AutoClassifyNewMail = saved.AutoClassifyNewMail;
        AutoCreateLabels = saved.AutoCreateLabels;

        // The provider is set first: selecting it fills in its suggested address and model.
        SelectedProvider = ProviderOptions.First(o => o.Code == saved.Provider.ToString());
        Endpoint = saved.Endpoint;
        Model = saved.Model;
        MaxInputCharacters = saved.MaxInputCharacters;
        _savedOptions = (saved.AutoClassifyNewMail, saved.AutoCreateLabels);
        _baseline = (saved.Provider.ToString(), saved.Endpoint.Trim(), saved.Model.Trim(), saved.MaxInputCharacters);
        _active = (saved.Provider.ToString(), saved.Endpoint.Trim(), saved.Model.Trim());
        _activeDestination = saved.IsReady && AiEndpoint.TryParse(saved.Endpoint, out var savedEndpoint)
            ? AiEndpoint.Destination(saved.Provider, savedEndpoint)
            : null;
        _loading = false;
        KeyCheck = RefreshStoredKeyAsync();
    }

    /// <summary>
    /// Gets the providers.
    /// </summary>
    public IReadOnlyList<ChoiceOptionViewModel> ProviderOptions { get; }

    /// <summary>
    /// Gets a value indicating whether the AI features are on: the saved service was tested successfully and the user
    /// agreed to send content to it. It changes only through a successful test or by switching AI off.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseAutoClassify))]
    [NotifyPropertyChangedFor(nameof(CanChooseAutoCreateLabels))]
    [NotifyPropertyChangedFor(nameof(StatusTitle))]
    [NotifyPropertyChangedFor(nameof(ActiveSummary))]
    [NotifyPropertyChangedFor(nameof(PrimaryActionText))]
    [NotifyPropertyChangedFor(nameof(ShowPrimaryAction))]
    [NotifyPropertyChangedFor(nameof(ShowRetest))]
    [NotifyPropertyChangedFor(nameof(ShowPendingNotice))]
    public partial bool IsActive { get; private set; }

    /// <summary>
    /// Gets or sets a value indicating whether a connection test or a "test and turn on" is running; only one runs at a
    /// time, because both report into the same status lines.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EnableCommand))]
    [NotifyCanExecuteChangedFor(nameof(TestCommand))]
    private partial bool IsChecking { get; set; }

    /// <summary>
    /// Gets a value indicating whether a test can start.
    /// </summary>
    private bool CanStartCheck => !IsChecking;

    /// <summary>
    /// Gets or sets a value indicating whether new mail is classified and labelled automatically. Ticking it is the
    /// user's agreement; there is no further question.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseAutoCreateLabels))]
    public partial bool AutoClassifyNewMail { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the automatic classification may create labels.
    /// </summary>
    [ObservableProperty]
    public partial bool AutoCreateLabels { get; set; }

    /// <summary>
    /// Gets a value indicating whether the automatic classification can be chosen: it needs AI to be switched on.
    /// </summary>
    public bool CanChooseAutoClassify => IsActive;

    /// <summary>
    /// Gets a value indicating whether creating labels automatically can be chosen: it needs the automatic classification.
    /// </summary>
    public bool CanChooseAutoCreateLabels => IsActive && AutoClassifyNewMail;

    /// <summary>
    /// Gets the headline of the status card.
    /// </summary>
    public string StatusTitle => IsActive ? _localizer["Ai_StatusOn"] : _localizer["Ai_StatusOff"];

    /// <summary>
    /// Gets the service in use while AI is on (host and model), or an empty text.
    /// </summary>
    public string ActiveSummary
    {
        get
        {
            if (!IsActive)
            {
                return string.Empty;
            }

            var host = AiEndpoint.TryParse(_active.Endpoint, out var endpoint) ? endpoint.Authority : _active.Endpoint;
            return $"{host} · {_active.Model}";
        }
    }

    /// <summary>
    /// Gets the caption of the main button: it tests the shown service and then switches AI on or saves the change.
    /// </summary>
    public string PrimaryActionText => IsActive ? _localizer["Ai_TestAndSave"] : _localizer["Ai_TestAndEnable"];

    /// <summary>
    /// Gets a value indicating whether the main button is shown: AI is off, or the shown service was changed.
    /// </summary>
    public bool ShowPrimaryAction => !IsActive || HasUnsavedChanges;

    /// <summary>
    /// Gets a value indicating whether the button that only tests the service in use is shown.
    /// </summary>
    public bool ShowRetest => IsActive && !HasUnsavedChanges;

    /// <summary>
    /// Gets a value indicating whether the notice that the shown changes are not in use yet is shown.
    /// </summary>
    public bool ShowPendingNotice => IsActive && HasUnsavedChanges;

    /// <summary>
    /// Gets a value indicating whether the stored key can be removed.
    /// </summary>
    public bool CanRemoveKey => HasStoredKey;

    /// <summary>
    /// Gets a value indicating whether the service settings shown differ from the saved ones.
    /// </summary>
    public bool HasUnsavedChanges =>
        SelectedProvider is { } provider
        && (provider.Code != _baseline.Provider
            || Endpoint.Trim() != _baseline.Endpoint
            || (Model?.Trim() ?? string.Empty) != _baseline.Model
            || MaxInputCharacters != _baseline.Limit
            || !string.IsNullOrWhiteSpace(ApiKey));

    /// <summary>
    /// Gets or sets the selected provider.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges))]
    public partial ChoiceOptionViewModel SelectedProvider { get; set; }

    /// <summary>
    /// Gets or sets the service address.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges))]
    public partial string Endpoint { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the model identifier.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges))]
    public partial string? Model { get; set; }

    /// <summary>
    /// Gets or sets the input limit; <see langword="null"/> while the box is empty.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges))]
    public partial decimal? MaxInputCharacters { get; set; }

    /// <summary>
    /// Gets or sets the newly typed API key.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges))]
    public partial string ApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether a key is stored for the shown destination.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeyPlaceholder))]
    [NotifyPropertyChangedFor(nameof(CanRemoveKey))]
    [NotifyCanExecuteChangedFor(nameof(RemoveKeyCommand))]
    public partial bool HasStoredKey { get; set; }

    /// <summary>
    /// Gets or sets the outcome of the last action, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? StatusText { get; set; }

    /// <summary>
    /// Gets or sets the problem of the last action, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? ErrorText { get; set; }

    /// <summary>
    /// Gets the suggested models of the selected provider.
    /// </summary>
    public IReadOnlyList<string> ModelSuggestions => Provider == AiProvider.Claude ? AiModels.Claude : [];

    /// <summary>
    /// Gets a value indicating whether the selected provider has suggested models, so the model is picked from a
    /// drop-down; otherwise it is typed into a plain text box.
    /// </summary>
    public bool HasModelSuggestions => Provider == AiProvider.Claude;

    /// <summary>
    /// Gets the text shown in the empty key box.
    /// </summary>
    public string KeyPlaceholder
    {
        get
        {
            if (HasStoredKey)
            {
                return _localizer["Ai_KeySaved"];
            }

            return Provider == AiProvider.Claude ? _localizer["Ai_KeyEmpty"] : _localizer["Ai_KeyOptional"];
        }
    }

    /// <summary>
    /// Gets the latest check for a stored key, so tests can wait for it.
    /// </summary>
    internal Task KeyCheck { get; private set; }

    /// <summary>
    /// Gets the latest save of the switches, so tests can wait for it.
    /// </summary>
    internal Task OptionsSave { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Puts the service settings back to what was saved, dropping what was typed.
    /// </summary>
    public void DiscardChanges()
    {
        SelectedProvider = ProviderOptions.First(o => o.Code == _baseline.Provider);
        Endpoint = _baseline.Endpoint;
        Model = _baseline.Model;
        MaxInputCharacters = _baseline.Limit;
        ApiKey = string.Empty;
        ClearOutcome();
    }

    /// <summary>
    /// Gets the selected provider.
    /// </summary>
    private AiProvider Provider => Enum.Parse<AiProvider>(SelectedProvider.Code);

    /// <summary>
    /// Cancels a running connection test; call it when the window has closed.
    /// </summary>
    public void Detach()
    {
        TestCommand.Cancel();
        EnableCommand.Cancel();
    }

    /// <summary>
    /// Re-reads the texts built by this view model after the language changed.
    /// </summary>
    public void RefreshLanguage()
    {
        foreach (var option in ProviderOptions)
        {
            option.RefreshLanguage();
        }

        OnPropertyChanged(nameof(KeyPlaceholder));
        OnPropertyChanged(nameof(StatusTitle));
        OnPropertyChanged(nameof(PrimaryActionText));
    }

    /// <summary>
    /// Announces the properties that depend on <see cref="HasUnsavedChanges"/>, which is computed.
    /// </summary>
    /// <param name="e">The change.</param>
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(HasUnsavedChanges))
        {
            OnPropertyChanged(nameof(ShowPrimaryAction));
            OnPropertyChanged(nameof(ShowRetest));
            OnPropertyChanged(nameof(ShowPendingNotice));
        }
    }

    /// <summary>
    /// Shows the address and model of the newly selected provider: the saved ones if it is the saved provider,
    /// otherwise the suggested ones. A typed key belongs to the previous provider and is dropped.
    /// </summary>
    /// <param name="value">The new selection.</param>
    partial void OnSelectedProviderChanged(ChoiceOptionViewModel value)
    {
        if (value is null)
        {
            return;
        }

        var saved = _settings.Ai;
        var isSaved = saved.Provider == Provider;
        OnPropertyChanged(nameof(ModelSuggestions));
        OnPropertyChanged(nameof(HasModelSuggestions));
        OnPropertyChanged(nameof(KeyPlaceholder));
        ApiKey = string.Empty;
        Endpoint = isSaved ? saved.Endpoint : AiEndpoint.DefaultFor(Provider);
        Model = isSaved ? saved.Model : Provider == AiProvider.Claude ? AiModels.DefaultClaudeModel : string.Empty;
        KeyCheck = RefreshStoredKeyAsync();
    }

    /// <summary>
    /// Checks for a stored key of the newly typed destination.
    /// </summary>
    /// <param name="value">The new address.</param>
    partial void OnEndpointChanged(string value)
    {
        KeyCheck = RefreshStoredKeyAsync();
    }

    /// <summary>
    /// Saves the switches at once.
    /// </summary>
    /// <param name="value">The new value.</param>
    partial void OnAutoClassifyNewMailChanged(bool value)
    {
        SaveOptionsIfChosen();
    }

    /// <summary>
    /// Saves the switches at once.
    /// </summary>
    /// <param name="value">The new value.</param>
    partial void OnAutoCreateLabelsChanged(bool value)
    {
        SaveOptionsIfChosen();
    }

    /// <summary>
    /// Starts saving the switches unless the change was made by this view model itself.
    /// </summary>
    private void SaveOptionsIfChosen()
    {
        if (!_loading)
        {
            OptionsSave = SaveOptionsAsync(OptionsSave);
        }
    }

    /// <summary>
    /// Saves the switches after the previous save has finished, so saves never overlap; when that fails, the switches
    /// this save changed go back to what is stored and the problem is shown.
    /// </summary>
    /// <param name="previous">The save that must finish first; it never fails, because it shows its own problems.</param>
    /// <returns>A task that completes when the switches are saved or put back.</returns>
    private async Task SaveOptionsAsync(Task previous)
    {
        await previous;
        ErrorText = null;

        // Read after the wait: an earlier save that failed has put its switch back by now.
        var options = (AutoClassifyNewMail, AutoCreateLabels);
        try
        {
            await _dispatcher.SendAsync(new SetAiOptionsCommand(options.AutoClassifyNewMail, options.AutoCreateLabels));
            _savedOptions = options;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // This is the UI boundary: show the failure and put the switches this save changed back, so they match what
            // is stored. A switch the user has changed again since is left alone; its own save follows.
            ErrorText = _localizer.Format("Error_Format", _localizer["Settings_SaveFailed"], ex.Message);
            _loading = true;
            try
            {
                if (AutoClassifyNewMail == options.AutoClassifyNewMail)
                {
                    AutoClassifyNewMail = _savedOptions.AutoClassify;
                }

                if (AutoCreateLabels == options.AutoCreateLabels)
                {
                    AutoCreateLabels = _savedOptions.AutoCreateLabels;
                }
            }
            finally
            {
                _loading = false;
            }
        }
    }

    /// <summary>
    /// Validates the values, asks before content could reach a new destination, tests the service and only then saves
    /// the values and switches AI on. Any failure leaves the saved settings, and so the state of AI, as they were.
    /// </summary>
    /// <param name="cancellationToken">Cancelled when the window closes.</param>
    /// <returns>A task that completes when AI is on or the problem is shown.</returns>
    [RelayCommand(CanExecute = nameof(CanStartCheck))]
    private async Task EnableAsync(CancellationToken cancellationToken)
    {
        ClearOutcome();
        IsChecking = true;
        var provider = Provider;
        var address = Endpoint;
        var model = Model?.Trim() ?? string.Empty;
        var typedKey = ApiKey;
        var typedLimit = MaxInputCharacters;
        var key = string.IsNullOrWhiteSpace(typedKey) ? null : typedKey.Trim();

        try
        {
            if (await ValidateAsync(provider, address, model, key) is not { } endpoint)
            {
                return;
            }

            // Asked before the test: the test sends the key to the address.
            if (_settings.Ai.ConfirmedDestination != AiEndpoint.Destination(provider, endpoint)
                && !await _dialogs.ConfirmAsync(
                    _localizer["Ai_ConsentTitle"],
                    _localizer.Format("Ai_ConsentMessage", endpoint.Authority),
                    _localizer["Ai_ConsentAllow"]))
            {
                return;
            }

            var limit = typedLimit is { } typed
                ? (int)Math.Clamp(typed, AiConfiguration.MinInputCharacters, AiConfiguration.MaxAllowedInputCharacters)
                : AiConfiguration.DefaultMaxInputCharacters;
            StatusText = _localizer["Ai_Testing"];
            await _dispatcher.SendAsync(new EnableAiCommand(provider, address, model, limit, key), cancellationToken);

            // The test can take minutes: what the user typed meanwhile is theirs and stays.
            if (MaxInputCharacters == typedLimit)
            {
                MaxInputCharacters = limit;
            }

            if (ApiKey == typedKey)
            {
                ApiKey = string.Empty;
            }

            _baseline = (provider.ToString(), address.Trim(), model, limit);
            _active = (provider.ToString(), address.Trim(), model);
            _activeDestination = AiEndpoint.Destination(provider, endpoint);
            IsActive = true;
            OnPropertyChanged(nameof(HasUnsavedChanges));
            OnPropertyChanged(nameof(ActiveSummary));
            await RefreshStoredKeyAsync();
            StatusText = _localizer["Ai_EnabledNow"];
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The window closed; there is nobody to tell.
            StatusText = null;
        }
        catch (AiException ex)
        {
            StatusText = null;
            ErrorText = AiFailureText.Describe(_localizer, ex.Failure);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // This is the UI boundary: saving or reading the stored key can fail too.
            StatusText = null;
            ErrorText = _localizer.Format("Error_Format", _localizer["Ai_ErrorUnknown"], ex.Message);
        }
        finally
        {
            IsChecking = false;
        }
    }

    /// <summary>
    /// Switches AI off. The service settings, the key and the agreement are kept.
    /// </summary>
    /// <returns>A task that completes when AI is off or the problem is shown.</returns>
    [RelayCommand]
    private async Task DisableAsync()
    {
        ClearOutcome();
        TestCommand.Cancel();
        EnableCommand.Cancel();

        // A "test and turn on" that is ending must have finished before AI is switched off, or it could switch AI back
        // on afterwards; a cancelled test must have finished so that it cannot clear the message set below.
        foreach (var running in new[] { EnableCommand.ExecutionTask, TestCommand.ExecutionTask })
        {
            if (running is null)
            {
                continue;
            }

            try
            {
                await running;
            }
            catch (OperationCanceledException)
            {
                // Cancelling it is the point.
            }
        }

        ClearOutcome();
        try
        {
            await _dispatcher.SendAsync(new DisableAiCommand());
            IsActive = false;
            StatusText = _localizer["Ai_Disabled"];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // This is the UI boundary: show the failure in the window instead of crashing.
            ErrorText = _localizer.Format("Error_Format", _localizer["Settings_SaveFailed"], ex.Message);
        }
    }

    /// <summary>
    /// Asks the service for a tiny answer, using the values shown, without saving them.
    /// </summary>
    /// <param name="cancellationToken">Cancelled when the window closes.</param>
    /// <returns>A task that completes when the outcome is shown.</returns>
    [RelayCommand(CanExecute = nameof(CanStartCheck))]
    private async Task TestAsync(CancellationToken cancellationToken)
    {
        ClearOutcome();
        IsChecking = true;
        var provider = Provider;
        var address = Endpoint;
        var model = Model?.Trim() ?? string.Empty;
        var key = string.IsNullOrWhiteSpace(ApiKey) ? null : ApiKey.Trim();

        try
        {
            if (await ValidateAsync(provider, address, model, key) is null)
            {
                return;
            }

            StatusText = _localizer["Ai_Testing"];
            await _dispatcher.SendAsync(new TestAiConnectionCommand(provider, address, model, key), cancellationToken);
            StatusText = _localizer["Ai_TestSucceeded"];
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The window closed; there is nobody to tell.
            StatusText = null;
        }
        catch (AiException ex)
        {
            StatusText = null;
            ErrorText = AiFailureText.Describe(_localizer, ex.Failure);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // This is the UI boundary: reading the stored key can fail too.
            StatusText = null;
            ErrorText = _localizer.Format("Error_Format", _localizer["Ai_ErrorUnknown"], ex.Message);
        }
        finally
        {
            IsChecking = false;
        }
    }

    /// <summary>
    /// Removes the stored key of the shown provider.
    /// </summary>
    /// <returns>A task that completes when the key is removed or the problem is shown.</returns>
    [RelayCommand(CanExecute = nameof(CanRemoveKey))]
    private async Task RemoveKeyAsync()
    {
        ClearOutcome();
        try
        {
            // The service in use cannot work without its key, so AI goes off with it.
            var inUse = IsActive
                && _activeDestination is not null
                && AiEndpoint.TryParse(Endpoint, out var shown)
                && AiEndpoint.Destination(Provider, shown) == _activeDestination;
            if (inUse)
            {
                await _dispatcher.SendAsync(new DisableAiCommand());
                IsActive = false;
            }

            await _dispatcher.SendAsync(new RemoveAiKeyCommand(Provider));
            await RefreshStoredKeyAsync();
            StatusText = _localizer["Ai_KeyRemoved"];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // This is the UI boundary: show the failure in the window instead of crashing.
            ErrorText = _localizer.Format("Error_Format", _localizer["Settings_SaveFailed"], ex.Message);
        }
    }

    /// <summary>
    /// Checks that a request can be made with the values and shows what is missing.
    /// </summary>
    /// <param name="provider">The provider.</param>
    /// <param name="address">The typed address.</param>
    /// <param name="model">The model.</param>
    /// <param name="key">The typed key, if any.</param>
    /// <returns>The address, or <see langword="null"/> when something is missing.</returns>
    private async Task<Uri?> ValidateAsync(AiProvider provider, string address, string model, string? key)
    {
        if (!AiEndpoint.TryParse(address, out var endpoint))
        {
            ErrorText = _localizer["Ai_InvalidEndpoint"];
            return null;
        }

        if (model.Length == 0)
        {
            ErrorText = _localizer["Ai_ModelRequired"];
            return null;
        }

        if (provider == AiProvider.Claude
            && key is null
            && !await _dispatcher.SendAsync(new HasAiKeyQuery(provider, address)))
        {
            ErrorText = _localizer["Ai_KeyRequired"];
            return null;
        }

        return endpoint;
    }

    /// <summary>
    /// Looks up whether a key is stored for the shown destination. An answer that arrives after the destination changed
    /// is dropped.
    /// </summary>
    /// <returns>A task that completes when the answer is applied.</returns>
    private async Task RefreshStoredKeyAsync()
    {
        var provider = Provider;
        var address = Endpoint;
        bool stored;
        try
        {
            stored = AiEndpoint.TryParse(address, out _)
                && await _dispatcher.SendAsync(new HasAiKeyQuery(provider, address));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // This is the UI boundary: an unreadable secret store is shown, and the key can be typed again.
            ErrorText = _localizer.Format("Error_Format", _localizer["Ai_ErrorUnknown"], ex.Message);
            stored = false;
        }

        if (provider == Provider && address == Endpoint)
        {
            HasStoredKey = stored;
        }
    }

    /// <summary>
    /// Clears the messages of the previous action.
    /// </summary>
    private void ClearOutcome()
    {
        StatusText = null;
        ErrorText = null;
    }
}
