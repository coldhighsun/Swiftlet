using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Swiftlet.Application.Ai;
using Swiftlet.Desktop.Formatting;
using Swiftlet.Desktop.Localization;
using Swiftlet.Desktop.Services;

namespace Swiftlet.Desktop.ViewModels.Settings;

/// <summary>
/// The view model of the dialog that adds or changes one AI service. A service is saved only after it passed a
/// connection test, and talking to a destination no saved service uses needs the user's agreement first.
/// </summary>
public sealed partial class AiProfileViewModel : ObservableObject
{
    /// <summary>
    /// The settings store, read for the saved services.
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
    /// The identifier of the edited service, or of the one being added.
    /// </summary>
    private readonly Guid _id;

    /// <summary>
    /// The edited service, or <see langword="null"/> when one is being added.
    /// </summary>
    private readonly AiProfile? _saved;

    /// <summary>
    /// The values the dialog started with; what the form is compared with.
    /// </summary>
    private readonly (string Name, string Provider, string Endpoint, string Model, decimal? Limit, string Segment) _baseline;

    /// <summary>
    /// The destination the user agreed to in this dialog, so that saving after a test does not ask again.
    /// </summary>
    private string? _agreedDestination;

    /// <summary>
    /// Whether the question about dropping the changes is open.
    /// </summary>
    private bool _askingDiscard;

    /// <summary>
    /// Initializes a new instance of the <see cref="AiProfileViewModel"/> class.
    /// </summary>
    /// <param name="settings">The settings store.</param>
    /// <param name="dispatcher">The request dispatcher.</param>
    /// <param name="dialogs">The dialog service.</param>
    /// <param name="localizer">The localizer.</param>
    /// <param name="profileId">The service to change, or <see langword="null"/> to add one.</param>
    public AiProfileViewModel(
        IAiSettings settings,
        IRequestDispatcher dispatcher,
        IDialogService dialogs,
        ILocalizer localizer,
        Guid? profileId)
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

        _saved = settings.Ai.Profiles.FirstOrDefault(p => p.Id == profileId);
        _id = _saved?.Id ?? Guid.NewGuid();
        var provider = _saved?.Provider ?? AiProvider.Claude;

        // The provider is set first: selecting it fills in its suggested address and model.
        SelectedProvider = ProviderOptions.First(o => o.Code == provider.ToString());
        Name = _saved?.Name ?? string.Empty;
        if (_saved is not null)
        {
            Endpoint = _saved.Endpoint;
            Model = _saved.Model;
        }

        MaxInputCharacters = _saved?.MaxInputCharacters ?? AiConfiguration.DefaultMaxInputCharacters;
        SegmentOptions =
        [
            new ChoiceOptionViewModel(nameof(AiTranslationSegment.Small), () => localizer["Ai_SegmentSmall"]),
            new ChoiceOptionViewModel(nameof(AiTranslationSegment.Standard), () => localizer["Ai_SegmentStandard"]),
            new ChoiceOptionViewModel(nameof(AiTranslationSegment.Large), () => localizer["Ai_SegmentLarge"]),
        ];
        var segment = _saved?.TranslationSegment ?? AiTranslationSegment.Standard;
        SelectedSegment = SegmentOptions.First(o => o.Code == segment.ToString());
        _baseline = (Name, SelectedProvider.Code, Endpoint, Model ?? string.Empty, MaxInputCharacters, SelectedSegment.Code);
        KeyCheck = RefreshStoredKeyAsync();
    }

    /// <summary>
    /// Raised when the dialog should close.
    /// </summary>
    public event EventHandler? CloseRequested;

    /// <summary>
    /// Gets a value indicating whether the service was saved.
    /// </summary>
    public bool IsSaved { get; private set; }

    /// <summary>
    /// Gets the title of the dialog.
    /// </summary>
    public string Title => _saved is null ? _localizer["Ai_AddTitle"] : _localizer["Ai_EditTitle"];

    /// <summary>
    /// Gets the providers.
    /// </summary>
    public IReadOnlyList<ChoiceOptionViewModel> ProviderOptions { get; }

    /// <summary>
    /// Gets or sets the name of the service.
    /// </summary>
    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the selected provider.
    /// </summary>
    [ObservableProperty]
    public partial ChoiceOptionViewModel SelectedProvider { get; set; }

    /// <summary>
    /// Gets or sets the service address.
    /// </summary>
    [ObservableProperty]
    public partial string Endpoint { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the model identifier.
    /// </summary>
    [ObservableProperty]
    public partial string? Model { get; set; }

    /// <summary>
    /// Gets or sets the input limit; <see langword="null"/> while the box is empty.
    /// </summary>
    [ObservableProperty]
    public partial decimal? MaxInputCharacters { get; set; }

    /// <summary>
    /// Gets the sizes of the parts of a long message when translating.
    /// </summary>
    public IReadOnlyList<ChoiceOptionViewModel> SegmentOptions { get; }

    /// <summary>
    /// Gets or sets the selected size of those parts.
    /// </summary>
    [ObservableProperty]
    public partial ChoiceOptionViewModel SelectedSegment { get; set; }

    /// <summary>
    /// Gets or sets the newly typed API key.
    /// </summary>
    [ObservableProperty]
    public partial string ApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether a key is stored for the shown destination.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeyPlaceholder))]
    public partial bool HasStoredKey { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether a test or a save is running; only one runs at a time, and the form cannot
    /// be changed meanwhile.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(TestCommand))]
    private partial bool IsChecking { get; set; }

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
    /// Gets a value indicating whether the form can be changed and a check can start.
    /// </summary>
    public bool IsIdle => !IsChecking;

    /// <summary>
    /// Gets a value indicating whether the form differs from what the dialog started with.
    /// </summary>
    public bool HasUnsavedChanges =>
        Name != _baseline.Name
        || SelectedProvider.Code != _baseline.Provider
        || Endpoint != _baseline.Endpoint
        || (Model ?? string.Empty) != _baseline.Model
        || MaxInputCharacters != _baseline.Limit
        || SelectedSegment.Code != _baseline.Segment
        || !string.IsNullOrWhiteSpace(ApiKey);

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
    /// Gets the selected provider.
    /// </summary>
    private AiProvider Provider => Enum.Parse<AiProvider>(SelectedProvider.Code);

    /// <summary>
    /// Cancels a running check; call it when the dialog is about to close.
    /// </summary>
    public void Detach()
    {
        TestCommand.Cancel();
        SaveCommand.Cancel();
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

        var isSaved = _saved?.Provider == Provider;
        OnPropertyChanged(nameof(ModelSuggestions));
        OnPropertyChanged(nameof(HasModelSuggestions));
        OnPropertyChanged(nameof(KeyPlaceholder));
        ApiKey = string.Empty;
        Endpoint = isSaved ? _saved!.Endpoint : AiEndpoint.DefaultFor(Provider);
        Model = isSaved ? _saved!.Model : Provider == AiProvider.Claude ? AiModels.DefaultClaudeModel : string.Empty;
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
    /// Validates the values, asks before anything reaches a new destination, tests the service and only then saves it
    /// and closes the dialog. Any failure leaves the saved settings as they were.
    /// </summary>
    /// <param name="cancellationToken">Cancelled when the dialog closes.</param>
    /// <returns>A task that completes when the service is saved or the problem is shown.</returns>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        await CheckAsync(
            requireName: true,
            async (provider, address, model, key) =>
            {
                var limit = MaxInputCharacters is { } typed
                    ? (int)Math.Clamp(typed, AiConfiguration.MinInputCharacters, AiConfiguration.MaxAllowedInputCharacters)
                    : AiConfiguration.DefaultMaxInputCharacters;
                var segment = Enum.Parse<AiTranslationSegment>(SelectedSegment.Code);
                await _dispatcher.SendAsync(
                    new SaveAiProfileCommand(_id, Name.Trim(), provider, address, model, limit, key, segment),
                    cancellationToken);
                IsSaved = true;
                StatusText = null;
                CloseRequested?.Invoke(this, EventArgs.Empty);
            },
            cancellationToken);
    }

    /// <summary>
    /// Asks the service for a tiny answer, using the values shown, without saving them.
    /// </summary>
    /// <param name="cancellationToken">Cancelled when the dialog closes.</param>
    /// <returns>A task that completes when the outcome is shown.</returns>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task TestAsync(CancellationToken cancellationToken)
    {
        await CheckAsync(
            requireName: false,
            async (provider, address, model, key) =>
            {
                await _dispatcher.SendAsync(
                    new TestAiConnectionCommand(_id, provider, address, model, key), cancellationToken);
                StatusText = _localizer["Ai_TestSucceeded"];
            },
            cancellationToken);
    }

    /// <summary>
    /// Closes the dialog, asking first when something would be lost.
    /// </summary>
    /// <returns>A task that completes when the request was made or the user chose to stay.</returns>
    [RelayCommand]
    private async Task CancelAsync()
    {
        // First of all, so that a running save cannot succeed while the user is asked about discarding.
        Detach();

        if (!IsSaved && HasUnsavedChanges)
        {
            // Only one question at a time: another way out while it is open counts as staying.
            if (_askingDiscard)
            {
                return;
            }

            _askingDiscard = true;
            try
            {
                if (!await _dialogs.ConfirmAsync(
                        _localizer["Ai_UnsavedTitle"], _localizer["Ai_UnsavedMessage"], _localizer["Ai_Discard"]))
                {
                    return;
                }
            }
            finally
            {
                _askingDiscard = false;
            }
        }

        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Runs a test or a save: validation, the question about a new destination, the request and the report of a problem.
    /// </summary>
    /// <param name="requireName">Whether a usable name is needed.</param>
    /// <param name="request">The request, given the provider, address, model and typed key.</param>
    /// <param name="cancellationToken">Cancelled when the dialog closes.</param>
    /// <returns>A task that completes when the request ended.</returns>
    private async Task CheckAsync(
        bool requireName,
        Func<AiProvider, string, string, string?, Task> request,
        CancellationToken cancellationToken)
    {
        StatusText = null;
        ErrorText = null;
        IsChecking = true;
        var provider = Provider;
        var address = Endpoint;
        var model = Model?.Trim() ?? string.Empty;
        var key = string.IsNullOrWhiteSpace(ApiKey) ? null : ApiKey.Trim();

        try
        {
            if (requireName && !ValidateName())
            {
                return;
            }

            if (await ValidateAsync(provider, address, model, key) is not { } endpoint)
            {
                return;
            }

            // Asked before the request: it sends the key to the address.
            if (!await AgreeToDestinationAsync(provider, endpoint))
            {
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            StatusText = _localizer["Ai_Testing"];
            await request(provider, address, model, key);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The dialog closed; there is nobody to tell.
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
    /// Checks the name and shows what is wrong with it.
    /// </summary>
    /// <returns><see langword="true"/> if it can be used.</returns>
    private bool ValidateName()
    {
        var name = Name.Trim();
        if (name.Length == 0)
        {
            ErrorText = _localizer["Ai_NameRequired"];
            return false;
        }

        if (_settings.Ai.Profiles.Any(p => p.Id != _id && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            ErrorText = _localizer["Ai_NameTaken"];
            return false;
        }

        return true;
    }

    /// <summary>
    /// Asks the user before anything is sent to a destination that no saved service uses.
    /// </summary>
    /// <param name="provider">The provider.</param>
    /// <param name="endpoint">The address.</param>
    /// <returns><see langword="true"/> if the destination may be used.</returns>
    private async Task<bool> AgreeToDestinationAsync(AiProvider provider, Uri endpoint)
    {
        var destination = AiEndpoint.Destination(provider, endpoint);
        if (destination == _agreedDestination
            || _settings.Ai.Profiles.Any(p => p.ConfirmedDestination == destination))
        {
            return true;
        }

        if (!await _dialogs.ConfirmAsync(
                _localizer["Ai_ConsentTitle"],
                _localizer.Format("Ai_ConsentMessage", endpoint.Authority),
                _localizer["Ai_ConsentAllow"]))
        {
            return false;
        }

        _agreedDestination = destination;
        return true;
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
            && !await _dispatcher.SendAsync(new HasAiKeyQuery(_id, provider, address)))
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
                && await _dispatcher.SendAsync(new HasAiKeyQuery(_id, provider, address));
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
}
