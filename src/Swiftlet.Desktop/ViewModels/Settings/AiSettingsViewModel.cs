using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Swiftlet.Application.Ai;
using Swiftlet.Desktop.Formatting;
using Swiftlet.Desktop.Localization;
using Swiftlet.Desktop.Services;

namespace Swiftlet.Desktop.ViewModels.Settings;

/// <summary>
/// The view model of the AI page of the settings window. Unlike the other pages it saves only on request, because
/// sending mail content to a new destination needs the user's agreement.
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
    /// The three switches as they were last saved.
    /// </summary>
    private (bool Enabled, bool AutoClassify, bool AutoCreateLabels) _savedOptions;

    /// <summary>
    /// The service values as they were last saved or loaded; what the form is compared with.
    /// </summary>
    private (string Provider, string Endpoint, string Model, decimal Limit) _baseline;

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
        IsEnabled = saved.IsEnabled;
        AutoClassifyNewMail = saved.AutoClassifyNewMail;
        AutoCreateLabels = saved.AutoCreateLabels;

        // The provider is set first: selecting it fills in its suggested address and model.
        SelectedProvider = ProviderOptions.First(o => o.Code == saved.Provider.ToString());
        Endpoint = saved.Endpoint;
        Model = saved.Model;
        MaxInputCharacters = saved.MaxInputCharacters;
        _savedOptions = (saved.IsEnabled, saved.AutoClassifyNewMail, saved.AutoCreateLabels);
        _baseline = (saved.Provider.ToString(), saved.Endpoint.Trim(), saved.Model.Trim(), saved.MaxInputCharacters);
        _loading = false;
        KeyCheck = RefreshStoredKeyAsync();
    }

    /// <summary>
    /// Gets the providers.
    /// </summary>
    public IReadOnlyList<ChoiceOptionViewModel> ProviderOptions { get; }

    /// <summary>
    /// Gets or sets a value indicating whether the AI features are switched on.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseAutoClassify))]
    [NotifyPropertyChangedFor(nameof(CanChooseAutoCreateLabels))]
    [NotifyPropertyChangedFor(nameof(CanEditService))]
    [NotifyPropertyChangedFor(nameof(CanRemoveKey))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(TestCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveKeyCommand))]
    public partial bool IsEnabled { get; set; }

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
    public bool CanChooseAutoClassify => IsEnabled;

    /// <summary>
    /// Gets a value indicating whether creating labels automatically can be chosen: it needs the automatic classification.
    /// </summary>
    public bool CanChooseAutoCreateLabels => IsEnabled && AutoClassifyNewMail;

    /// <summary>
    /// Gets a value indicating whether the service settings can be edited, saved and tested: they need AI to be on.
    /// </summary>
    public bool CanEditService => IsEnabled;

    /// <summary>
    /// Gets a value indicating whether the stored key can be removed.
    /// </summary>
    public bool CanRemoveKey => IsEnabled && HasStoredKey;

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
    partial void OnIsEnabledChanged(bool value)
    {
        if (!value)
        {
            // The buttons are disabled now; a test still running would only report into a greyed-out page.
            TestCommand.Cancel();
        }

        SaveOptionsIfChosen();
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
        var options = (IsEnabled, AutoClassifyNewMail, AutoCreateLabels);
        try
        {
            await _dispatcher.SendAsync(new SetAiOptionsCommand(options.IsEnabled, options.AutoClassifyNewMail, options.AutoCreateLabels));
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
                if (IsEnabled == options.IsEnabled)
                {
                    IsEnabled = _savedOptions.Enabled;
                }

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
    /// Validates the values, asks before content could reach a new destination, and saves.
    /// </summary>
    /// <returns>A task that completes when the settings are saved or the problem is shown.</returns>
    [RelayCommand(CanExecute = nameof(CanEditService))]
    private async Task SaveAsync()
    {
        ClearOutcome();
        var provider = Provider;
        var address = Endpoint;
        var model = Model?.Trim() ?? string.Empty;
        var key = string.IsNullOrWhiteSpace(ApiKey) ? null : ApiKey.Trim();
        var enabled = IsEnabled;

        try
        {
            if (enabled)
            {
                if (await ValidateAsync(provider, address, model, key) is not { } endpoint)
                {
                    return;
                }

                if (_settings.Ai.ConfirmedDestination != AiEndpoint.Destination(provider, endpoint)
                    && !await _dialogs.ConfirmAsync(
                        _localizer["Ai_ConsentTitle"],
                        _localizer.Format("Ai_ConsentMessage", endpoint.Authority),
                        _localizer["Ai_ConsentAllow"]))
                {
                    return;
                }
            }

            var limit = MaxInputCharacters is { } typed
                ? (int)Math.Clamp(typed, AiConfiguration.MinInputCharacters, AiConfiguration.MaxAllowedInputCharacters)
                : AiConfiguration.DefaultMaxInputCharacters;
            await _dispatcher.SendAsync(new SaveAiSettingsCommand(
                enabled, provider, address, model, limit, key, AutoClassifyNewMail, AutoCreateLabels));
            MaxInputCharacters = limit;
            ApiKey = string.Empty;
            _baseline = (provider.ToString(), address.Trim(), model, limit);
            OnPropertyChanged(nameof(HasUnsavedChanges));
            await RefreshStoredKeyAsync();
            StatusText = _localizer["Ai_Saved"];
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
    [RelayCommand(CanExecute = nameof(CanEditService))]
    private async Task TestAsync(CancellationToken cancellationToken)
    {
        ClearOutcome();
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
