using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Swiftlet.Desktop.Localization;
using Swiftlet.Domain.Drafts;

namespace Swiftlet.Desktop.ViewModels.Main;

/// <summary>
/// One local draft as listed on the local drafts page.
/// </summary>
/// <param name="Id">The identifier of the draft.</param>
/// <param name="AccountId">The account the message is written from.</param>
/// <param name="Recipients">The recipients as typed, or a placeholder when there are none.</param>
/// <param name="HasRecipients">Whether the draft has recipients; without them the placeholder is shown dimmed.</param>
/// <param name="Subject">The subject, or a placeholder when there is none.</param>
/// <param name="HasSubject">Whether the draft has a subject; without one the placeholder is shown dimmed.</param>
/// <param name="Preview">The start of the text; may be empty.</param>
/// <param name="TimeText">When the draft was last saved: the time today, the day this year, else the date.</param>
/// <param name="HasAttachments">Whether the message has attachments.</param>
/// <param name="Initial">The initial shown in the avatar, taken from the account.</param>
/// <param name="AvatarColor">The color of the avatar as a hex string, the account color.</param>
/// <param name="AccountName">The name of the account in the tree.</param>
/// <param name="ShowAccountName">Whether the account name is shown; only while there is more than one account.</param>
public sealed record LocalDraftRow(
    Guid Id,
    Guid AccountId,
    string Recipients,
    bool HasRecipients,
    string Subject,
    bool HasSubject,
    string Preview,
    string TimeText,
    bool HasAttachments,
    string Initial,
    string AvatarColor,
    string AccountName,
    bool ShowAccountName)
{
    /// <summary>
    /// Gets a value indicating whether there is text to preview.
    /// </summary>
    public bool HasPreview => Preview.Length > 0;

    /// <summary>
    /// Gets the brush of the avatar; made when first drawn, so a list that is never drawn creates no UI objects.
    /// </summary>
    public IBrush AvatarBrush => field ??= new SolidColorBrush(Color.Parse(AvatarColor));
}

/// <summary>
/// The page of the "Local drafts" node: the drafts as rows like the message list, each with buttons to continue writing
/// or delete that appear under the pointer.
/// </summary>
/// <param name="localizer">The localizer.</param>
/// <param name="open">Opens a draft in a compose window.</param>
/// <param name="delete">Deletes a draft after a confirmation.</param>
public sealed partial class LocalDraftsPageViewModel(
    ILocalizer localizer,
    Func<LocalDraftRow, Task> open,
    Func<LocalDraftRow, Task> delete) : ObservableObject
{
    /// <summary>
    /// Gets the drafts, newest first.
    /// </summary>
    public ObservableCollection<LocalDraftRow> Rows { get; } = [];

    /// <summary>
    /// Gets or sets the selected draft; the keys Enter and Delete act on it.
    /// </summary>
    [ObservableProperty]
    public partial LocalDraftRow? SelectedRow { get; set; }

    /// <summary>
    /// Gets a value indicating whether there is no draft.
    /// </summary>
    public bool IsEmpty => Rows.Count == 0;

    /// <summary>
    /// Gets the number shown next to the title.
    /// </summary>
    public string CountText => Rows.Count.ToString(CultureInfo.CurrentCulture);

    /// <summary>
    /// Replaces the listed drafts.
    /// </summary>
    /// <param name="drafts">The drafts to show.</param>
    /// <param name="accounts">The account nodes, for the avatar and the name of each draft's account.</param>
    /// <param name="now">The current time, to word the time of each draft.</param>
    public void Load(IEnumerable<LocalDraftSummary> drafts, IReadOnlyList<AccountNodeViewModel> accounts, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        ArgumentNullException.ThrowIfNull(accounts);
        var selected = SelectedRow?.Id;
        Rows.Clear();
        foreach (var draft in drafts.OrderByDescending(d => d.UpdatedAt))
        {
            var account = accounts.FirstOrDefault(a => a.Account.Id == draft.AccountId);
            var hasRecipients = !string.IsNullOrWhiteSpace(draft.Recipients);
            var hasSubject = !string.IsNullOrWhiteSpace(draft.Subject);
            Rows.Add(new LocalDraftRow(
                draft.Id,
                draft.AccountId,
                hasRecipients ? draft.Recipients : localizer["LocalDrafts_NoRecipients"],
                hasRecipients,
                hasSubject ? draft.Subject : localizer["LocalDrafts_NoSubject"],
                hasSubject,
                draft.Preview,
                TimeText(draft.UpdatedAt, now),
                draft.HasAttachments,
                account?.Initial ?? "?",
                account?.Account.EffectiveColor ?? "#808080",
                account?.DisplayName ?? string.Empty,
                accounts.Count > 1));
        }

        SelectedRow = Rows.FirstOrDefault(r => r.Id == selected);
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CountText));
    }

    /// <summary>
    /// Words the time of a draft like the message list does: the time today, the day within the year, else the date.
    /// </summary>
    /// <param name="time">When the draft was saved.</param>
    /// <param name="now">The current time.</param>
    /// <returns>The text.</returns>
    internal static string TimeText(DateTimeOffset time, DateTimeOffset now)
    {
        var local = time.ToLocalTime();
        var today = now.ToLocalTime();
        if (local.Date == today.Date)
        {
            return local.ToString("t", CultureInfo.CurrentCulture);
        }

        return local.Year == today.Year
            ? local.ToString("M", CultureInfo.CurrentCulture)
            : local.ToString("d", CultureInfo.CurrentCulture);
    }

    /// <summary>
    /// Opens a draft to continue writing it.
    /// </summary>
    /// <param name="row">The draft.</param>
    /// <returns>A task that completes when the window was opened.</returns>
    [RelayCommand]
    private Task OpenAsync(LocalDraftRow? row)
    {
        return row is null ? Task.CompletedTask : open(row);
    }

    /// <summary>
    /// Deletes a draft.
    /// </summary>
    /// <param name="row">The draft.</param>
    /// <returns>A task that completes when the draft was deleted or the user declined.</returns>
    [RelayCommand]
    private Task DeleteAsync(LocalDraftRow? row)
    {
        return row is null ? Task.CompletedTask : delete(row);
    }
}
