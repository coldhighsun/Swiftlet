using CommunityToolkit.Mvvm.ComponentModel;
using Swiftlet.Application.Ai;

namespace Swiftlet.Desktop.ViewModels.Settings;

/// <summary>
/// One feature of the AI page: its name, the services it can use and the chosen one.
/// </summary>
/// <param name="feature">The feature.</param>
/// <param name="name">Gets the name in the current language.</param>
/// <param name="assign">Called when another service is chosen.</param>
public sealed partial class AiFeatureViewModel(AiFeature feature, Func<string> name, Action<AiFeature, Guid?> assign)
    : ObservableObject
{
    /// <summary>
    /// Gets the feature.
    /// </summary>
    public AiFeature Feature { get; } = feature;

    /// <summary>
    /// Gets the name.
    /// </summary>
    public string DisplayName => name();

    /// <summary>
    /// Gets the choices: none first, then every saved service.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<ChoiceOptionViewModel> Options { get; private set; } = [];

    /// <summary>
    /// Gets or sets the chosen service.
    /// </summary>
    [ObservableProperty]
    public partial ChoiceOptionViewModel? Selected { get; set; }

    /// <summary>
    /// Replaces the choices and selects the saved one.
    /// </summary>
    /// <param name="profiles">The saved services.</param>
    /// <param name="selected">The service the feature uses, or <see langword="null"/>.</param>
    /// <param name="unassigned">Gets the caption of the choice without a service.</param>
    public void Load(IReadOnlyList<AiProfile> profiles, Guid? selected, Func<string> unassigned)
    {
        Options =
        [
            new ChoiceOptionViewModel(string.Empty, unassigned),
            .. profiles.Where(p => p.IsReady).Select(p => new ChoiceOptionViewModel(p.Id.ToString(), () => p.Name)),
        ];
        var code = selected?.ToString() ?? string.Empty;
        Selected = Options.FirstOrDefault(o => o.Code == code) ?? Options[0];
    }

    /// <summary>
    /// Re-reads the texts after the language changed.
    /// </summary>
    public void RefreshLanguage()
    {
        OnPropertyChanged(nameof(DisplayName));
        foreach (var option in Options)
        {
            option.RefreshLanguage();
        }
    }

    /// <summary>
    /// Reports the choice. A drop-down whose choices are being replaced reports no selection for a moment, which is not
    /// a choice.
    /// </summary>
    /// <param name="value">The new selection.</param>
    partial void OnSelectedChanged(ChoiceOptionViewModel? value)
    {
        if (value is not null)
        {
            assign(Feature, Guid.TryParse(value.Code, out var id) ? id : null);
        }
    }
}
