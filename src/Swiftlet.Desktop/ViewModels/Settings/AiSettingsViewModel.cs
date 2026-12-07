using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Swiftlet.Application.Ai;
using Swiftlet.Desktop.Localization;
using Swiftlet.Desktop.Services;

namespace Swiftlet.Desktop.ViewModels.Settings;

/// <summary>
/// The view model of the AI page of the settings window: the saved services and which one each feature uses. Every choice
/// is saved at once; a feature without a service is not available.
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
    private bool _loading;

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
        Features =
        [
            new AiFeatureViewModel(AiFeature.Summary, () => localizer["Ai_Summarize"], Assign),
            new AiFeatureViewModel(AiFeature.Translation, () => localizer["Ai_Translate"], Assign),
            new AiFeatureViewModel(AiFeature.Writing, () => localizer["Ai_Writing"], Assign),
            new AiFeatureViewModel(AiFeature.Classification, () => localizer["Ai_FeatureClassification"], Assign),
        ];
        Reload();
    }

    /// <summary>
    /// Gets the saved services.
    /// </summary>
    public ObservableCollection<AiProfileItemViewModel> Profiles { get; } = [];

    /// <summary>
    /// Gets a value indicating whether a service is saved.
    /// </summary>
    public bool HasProfiles => Profiles.Count > 0;

    /// <summary>
    /// Gets the features with the service each uses.
    /// </summary>
    public IReadOnlyList<AiFeatureViewModel> Features { get; }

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
    /// Gets a value indicating whether the automatic classification can be chosen: classification needs a service.
    /// </summary>
    public bool CanChooseAutoClassify => _settings.Ai.IsAvailable(AiFeature.Classification);

    /// <summary>
    /// Gets a value indicating whether creating labels automatically can be chosen: it needs the automatic classification.
    /// </summary>
    public bool CanChooseAutoCreateLabels => CanChooseAutoClassify && AutoClassifyNewMail;

    /// <summary>
    /// Gets or sets the problem of the last action, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? ErrorText { get; set; }

    /// <summary>
    /// Gets the latest save, so tests can wait for it.
    /// </summary>
    internal Task Saving { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Re-reads the texts built by this view model after the language changed.
    /// </summary>
    public void RefreshLanguage()
    {
        foreach (var feature in Features)
        {
            feature.RefreshLanguage();
        }
    }

    /// <summary>
    /// Puts the services, the assignments and the switches as they are saved.
    /// </summary>
    private void Reload()
    {
        var saved = _settings.Ai;
        _loading = true;
        try
        {
            Profiles.Clear();
            foreach (var profile in saved.Profiles)
            {
                Profiles.Add(new AiProfileItemViewModel(profile));
            }

            foreach (var feature in Features)
            {
                feature.Load(
                    saved.Profiles,
                    saved.ProfileFor(feature.Feature)?.Id,
                    () => _localizer["Ai_Unassigned"]);
            }

            AutoClassifyNewMail = saved.AutoClassifyNewMail;
            AutoCreateLabels = saved.AutoCreateLabels;
        }
        finally
        {
            _loading = false;
        }

        OnPropertyChanged(nameof(HasProfiles));
        OnPropertyChanged(nameof(CanChooseAutoClassify));
        OnPropertyChanged(nameof(CanChooseAutoCreateLabels));
    }

    /// <summary>
    /// Saves the service the user chose for a feature.
    /// </summary>
    /// <param name="feature">The feature.</param>
    /// <param name="profileId">The service, or <see langword="null"/>.</param>
    private void Assign(AiFeature feature, Guid? profileId)
    {
        if (!_loading)
        {
            Saving = SaveAsync(Saving, () => new AssignAiFeatureCommand(feature, profileId));
        }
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
            var options = new SetAiOptionsCommand(AutoClassifyNewMail, AutoCreateLabels);
            Saving = SaveAsync(Saving, () => options);
        }
    }

    /// <summary>
    /// Saves one choice after the previous save has finished, so saves never overlap. When that fails the problem is
    /// shown and the page goes back to what is stored.
    /// </summary>
    /// <param name="previous">The save that must finish first; it never fails, because it shows its own problems.</param>
    /// <param name="command">Builds the command.</param>
    /// <returns>A task that completes when the choice is saved or put back.</returns>
    private async Task SaveAsync(Task previous, Func<Mediator.ICommand<Mediator.Unit>> command)
    {
        await previous;
        ErrorText = null;
        var sent = command();
        try
        {
            await _dispatcher.SendAsync(sent);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // This is the UI boundary: show the failure and put the page back to what is stored.
            ErrorText = _localizer.Format("Error_Format", _localizer["Settings_SaveFailed"], ex.Message);
            Reload();
            return;
        }

        if (sent is AssignAiFeatureCommand)
        {
            // Taking the service of the classification away also switches the automatic classification off.
            _loading = true;
            try
            {
                AutoClassifyNewMail = _settings.Ai.AutoClassifyNewMail;
            }
            finally
            {
                _loading = false;
            }
        }

        OnPropertyChanged(nameof(CanChooseAutoClassify));
        OnPropertyChanged(nameof(CanChooseAutoCreateLabels));
    }

    /// <summary>
    /// Opens the dialog that adds a service.
    /// </summary>
    /// <returns>A task that completes when the dialog was closed.</returns>
    [RelayCommand]
    private Task AddAsync()
    {
        return ShowProfileAsync(null);
    }

    /// <summary>
    /// Opens the dialog that changes a service.
    /// </summary>
    /// <param name="item">The service.</param>
    /// <returns>A task that completes when the dialog was closed.</returns>
    [RelayCommand]
    private Task EditAsync(AiProfileItemViewModel? item)
    {
        return item is null ? Task.CompletedTask : ShowProfileAsync(item.Id);
    }

    /// <summary>
    /// Shows the dialog of a service and reads the page again when something was saved.
    /// </summary>
    /// <param name="profileId">The service, or <see langword="null"/> to add one.</param>
    /// <returns>A task that completes when the dialog was closed.</returns>
    private async Task ShowProfileAsync(Guid? profileId)
    {
        ErrorText = null;
        await Saving;
        if (await _dialogs.ShowAiProfileAsync(profileId))
        {
            Reload();
        }
    }

    /// <summary>
    /// Removes a service after the user confirmed it, naming the features that lose it.
    /// </summary>
    /// <param name="item">The service.</param>
    /// <returns>A task that completes when the service is removed or the user chose to keep it.</returns>
    [RelayCommand]
    private async Task DeleteAsync(AiProfileItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        ErrorText = null;
        await Saving;
        var used = Features
            .Where(f => _settings.Ai.Assignments.For(f.Feature) == item.Id)
            .Select(f => f.DisplayName)
            .ToList();
        var message = used.Count == 0
            ? _localizer.Format("Ai_DeleteMessage", item.Name)
            : _localizer.Format("Ai_DeleteInUse", item.Name, string.Join(_localizer["Ai_ListSeparator"], used));
        if (!await _dialogs.ConfirmAsync(_localizer["Ai_DeleteTitle"], message, _localizer["Ai_DeleteService"]))
        {
            return;
        }

        try
        {
            await _dispatcher.SendAsync(new DeleteAiProfileCommand(item.Id));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // This is the UI boundary: show the failure in the window instead of crashing.
            ErrorText = _localizer.Format("Error_Format", _localizer["Settings_SaveFailed"], ex.Message);
        }

        // Also after a failure: the service may be gone although removing its key failed.
        Reload();
    }
}
