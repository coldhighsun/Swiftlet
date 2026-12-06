using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Desktop.ViewModels.Main;

/// <summary>
/// Where a search looks; the values are the positions of the entries of the scope list.
/// </summary>
public enum SearchScope
{
    /// <summary>
    /// The account the tree selection belongs to.
    /// </summary>
    CurrentAccount = 0,

    /// <summary>
    /// The selected folder.
    /// </summary>
    CurrentFolder = 1,

    /// <summary>
    /// Every account.
    /// </summary>
    AllAccounts = 2,
}

/// <summary>
/// The additional search conditions below the search box, hidden until the user asks for them.
/// </summary>
public sealed partial class SearchFilterViewModel : ObservableObject
{
    /// <summary>
    /// The clock that tells which day it is.
    /// </summary>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="SearchFilterViewModel"/> class without conditions.
    /// </summary>
    /// <param name="timeProvider">The clock; the system clock by default.</param>
    public SearchFilterViewModel(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        RefreshToday();
        Reset(null);
    }

    /// <summary>
    /// Gets or sets a value indicating whether the conditions are shown.
    /// </summary>
    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    /// <summary>
    /// Gets or sets the people condition, matched against the sender and the recipients.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    public partial string Participants { get; set; }

    /// <summary>
    /// Gets or sets the subject condition.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    public partial string Subject { get; set; }

    /// <summary>
    /// Gets or sets the first day searched.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters), nameof(HasInvalidDateRange))]
    [NotifyPropertyChangedFor(nameof(LatestDateFrom), nameof(EarliestDateTo), nameof(LatestDateTo))]
    public partial DateOnly? DateFrom { get; set; }

    /// <summary>
    /// Gets or sets the last day searched.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters), nameof(HasInvalidDateRange))]
    [NotifyPropertyChangedFor(nameof(LatestDateFrom), nameof(EarliestDateTo), nameof(LatestDateTo))]
    public partial DateOnly? DateTo { get; set; }

    /// <summary>
    /// Gets the current local day, after which nothing can have been sent.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LatestDateFrom), nameof(LatestDateTo))]
    public partial DateOnly Today { get; private set; }

    /// <summary>
    /// Gets or sets a value indicating whether only messages with attachments are searched.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    public partial bool HasAttachments { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether only unread messages are searched.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    public partial bool UnreadOnly { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether only starred messages are searched.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    public partial bool FlaggedOnly { get; set; }

    /// <summary>
    /// Gets or sets the position of the chosen entry of the scope list, a <see cref="SearchScope"/> value.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    public partial int ScopeIndex { get; set; }

    /// <summary>
    /// Gets a value indicating whether the tree selection belongs to an account that can be searched.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    public partial bool CanSearchAccount { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the tree selection is a folder that can be searched.
    /// </summary>
    [ObservableProperty]
    public partial bool CanSearchFolder { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the first day is after the last one.
    /// </summary>
    public bool HasInvalidDateRange => DateFrom > DateTo;

    /// <summary>
    /// Gets the last day the calendar of the first day offers: the last day searched, or today. It never lies before the
    /// first day, because a calendar cannot show a selection outside its bounds.
    /// </summary>
    public DateOnly LatestDateFrom
    {
        get
        {
            var latest = DateTo is { } last && last < Today ? last : Today;
            return DateFrom is { } first && first > latest ? first : latest;
        }
    }

    /// <summary>
    /// Gets the first day the calendar of the last day offers, if limited: the first day searched, but never one after
    /// the chosen last day.
    /// </summary>
    public DateOnly? EarliestDateTo => DateFrom > DateTo ? DateTo : DateFrom;

    /// <summary>
    /// Gets the last day the calendar of the last day offers: today, or a later day that is already chosen.
    /// </summary>
    public DateOnly LatestDateTo => DateTo is { } last && last > Today ? last : Today;

    /// <summary>
    /// Gets a value indicating whether a condition or a scope other than the default is set, so hidden conditions can be
    /// pointed out.
    /// </summary>
    public bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(Participants)
        || !string.IsNullOrWhiteSpace(Subject)
        || DateFrom is not null
        || DateTo is not null
        || HasAttachments
        || UnreadOnly
        || FlaggedOnly
        || ScopeIndex != (int)DefaultScope;

    /// <summary>
    /// Gets the scope used when the user chose none.
    /// </summary>
    private SearchScope DefaultScope => CanSearchAccount ? SearchScope.CurrentAccount : SearchScope.AllAccounts;

    /// <summary>
    /// Reads the current day again, which moves on while the application keeps running.
    /// </summary>
    public void RefreshToday()
    {
        Today = DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime);
    }

    /// <summary>
    /// Removes every condition and offers the scopes of a tree selection; whether the conditions are shown is kept.
    /// </summary>
    /// <param name="node">The selected tree node.</param>
    public void Reset(object? node)
    {
        Participants = string.Empty;
        Subject = string.Empty;
        DateFrom = null;
        DateTo = null;
        HasAttachments = false;
        UnreadOnly = false;
        FlaggedOnly = false;
        CanSearchAccount = node is FolderNodeViewModel or AccountNodeViewModel or UnifiedInboxAccountNodeViewModel;
        CanSearchFolder = node is FolderNodeViewModel;
        ScopeIndex = (int)DefaultScope;
    }

    /// <summary>
    /// Combines the search text and the entered conditions.
    /// </summary>
    /// <param name="text">The text of the search box.</param>
    /// <param name="node">The selected tree node, which the scope refers to.</param>
    /// <param name="timeZone">The time zone the entered days are in.</param>
    /// <returns>The criteria.</returns>
    public MessageSearchCriteria BuildCriteria(string text, object? node, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(timeZone);
        var scope = (SearchScope)ScopeIndex;
        var folder = node as FolderNodeViewModel;
        var accountId = scope == SearchScope.AllAccounts
            ? null
            : folder?.Account.Id ?? (node as AccountNodeViewModel)?.Account.Id ?? (node as UnifiedInboxAccountNodeViewModel)?.Account.Id;
        return new MessageSearchCriteria
        {
            Text = text.Trim(),
            Participants = Participants.Trim(),
            Subject = Subject.Trim(),
            SentFrom = StartOfDay(DateFrom, timeZone),
            // The last day is included, so the search ends where the next day starts.
            SentBefore = DateTo is { } last && last < DateOnly.MaxValue ? StartOfDay(last.AddDays(1), timeZone) : null,
            HasAttachments = HasAttachments,
            UnreadOnly = UnreadOnly,
            FlaggedOnly = FlaggedOnly,
            AccountId = accountId,
            FolderId = scope == SearchScope.CurrentFolder ? folder?.Folder.Id : null,
        };
    }

    /// <summary>
    /// Reads the current day when the conditions come into view.
    /// </summary>
    /// <param name="value">Whether the conditions are shown.</param>
    partial void OnIsExpandedChanged(bool value)
    {
        if (value)
        {
            RefreshToday();
        }
    }

    /// <summary>
    /// Hides the conditions, which stay as they are.
    /// </summary>
    [RelayCommand]
    private void Collapse()
    {
        IsExpanded = false;
    }

    /// <summary>
    /// Removes the first day searched.
    /// </summary>
    [RelayCommand]
    private void ClearDateFrom()
    {
        DateFrom = null;
    }

    /// <summary>
    /// Removes the last day searched.
    /// </summary>
    [RelayCommand]
    private void ClearDateTo()
    {
        DateTo = null;
    }

    /// <summary>
    /// Gets the instant a day starts.
    /// </summary>
    /// <param name="day">The day.</param>
    /// <param name="timeZone">The time zone of the day.</param>
    /// <returns>The instant, or <see langword="null"/> without a day or for the first day there is, which limits nothing.</returns>
    private static DateTimeOffset? StartOfDay(DateOnly? day, TimeZoneInfo timeZone)
    {
        if (day is not { } value || value == DateOnly.MinValue)
        {
            return null;
        }

        var midnight = value.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(midnight, timeZone.GetUtcOffset(midnight));
    }
}
