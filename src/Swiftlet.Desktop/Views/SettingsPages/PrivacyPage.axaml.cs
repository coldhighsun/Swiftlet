using Avalonia.Controls;
using Avalonia.Input;
using Swiftlet.Desktop.ViewModels.Settings;

namespace Swiftlet.Desktop.Views.SettingsPages;

/// <summary>
/// The page of the settings window showing the privacy and security settings.
/// </summary>
public partial class PrivacyPage : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PrivacyPage"/> class.
    /// </summary>
    public PrivacyPage()
    {
        InitializeComponent();

        // The key labelled "delete" on a Mac keyboard sends Backspace; Key.Delete is only fn+delete there.
        if (OperatingSystem.IsMacOS())
        {
            RulesList.KeyDown += OnRulesKeyDown;
        }
    }

    /// <summary>
    /// Removes the selected rule on Backspace, which is the "delete" key of a Mac keyboard.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnRulesKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Back && e.KeyModifiers == KeyModifiers.None
            && DataContext is SettingsViewModel { SelectedRemoteImageRule: { } rule } viewModel
            && viewModel.RemoveRemoteImageRuleCommand.CanExecute(rule))
        {
            viewModel.RemoveRemoteImageRuleCommand.Execute(rule);
            e.Handled = true;
        }
    }
}
