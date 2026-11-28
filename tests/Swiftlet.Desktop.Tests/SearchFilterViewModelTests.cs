using System.Globalization;
using AwesomeAssertions;
using Swiftlet.Desktop.Converters;
using Swiftlet.Desktop.ViewModels.Main;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests for <see cref="SearchFilterViewModel"/> and the date picker converter.
/// </summary>
public class SearchFilterViewModelTests
{
    /// <summary>
    /// Verifies days are turned into instants of the given time zone, the last day included.
    /// </summary>
    [Fact]
    public void BuildCriteria_Days_UsesTimeZoneMidnights()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(8), "test", "test");
        var filter = new SearchFilterViewModel { DateFrom = new DateOnly(2026, 3, 1), DateTo = new DateOnly(2026, 3, 1) };

        var criteria = filter.BuildCriteria(string.Empty, null, zone);

        criteria.SentFrom.Should().Be(new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.FromHours(8)));
        criteria.SentBefore.Should().Be(new DateTimeOffset(2026, 3, 2, 0, 0, 0, TimeSpan.FromHours(8)));
        filter.HasInvalidDateRange.Should().BeFalse();
    }

    /// <summary>
    /// Verifies the very first and last day limit nothing instead of failing.
    /// </summary>
    [Fact]
    public void BuildCriteria_ExtremeDays_LeaveRangeOpen()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(8), "test", "test");
        var filter = new SearchFilterViewModel { DateFrom = DateOnly.MinValue, DateTo = DateOnly.MaxValue };

        var criteria = filter.BuildCriteria(string.Empty, null, zone);

        criteria.IsEmpty.Should().BeTrue();
    }

    /// <summary>
    /// Verifies a filter without any entry builds empty criteria.
    /// </summary>
    [Fact]
    public void BuildCriteria_NothingEntered_IsEmpty()
    {
        var filter = new SearchFilterViewModel { Participants = "  " };

        var criteria = filter.BuildCriteria("  ", null, TimeZoneInfo.Utc);

        criteria.IsEmpty.Should().BeTrue();
    }

    /// <summary>
    /// Verifies without days each calendar offers everything up to today.
    /// </summary>
    [Fact]
    public void DayBounds_NoDays_EndToday()
    {
        var filter = new SearchFilterViewModel(new Clock { Now = new DateTimeOffset(2026, 3, 10, 12, 0, 0, TimeSpan.Zero) });

        filter.LatestDateFrom.Should().Be(new DateOnly(2026, 3, 10));
        filter.EarliestDateTo.Should().BeNull();
        filter.LatestDateTo.Should().Be(new DateOnly(2026, 3, 10));
    }

    /// <summary>
    /// Verifies each chosen day limits the calendar of the other one, and the change is announced.
    /// </summary>
    [Fact]
    public void DayBounds_ChosenDays_LimitEachOther()
    {
        var filter = new SearchFilterViewModel(new Clock { Now = new DateTimeOffset(2026, 3, 10, 12, 0, 0, TimeSpan.Zero) });
        var changed = new List<string?>();
        filter.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        filter.DateTo = new DateOnly(2026, 3, 5);
        filter.DateFrom = new DateOnly(2026, 3, 2);

        filter.LatestDateFrom.Should().Be(new DateOnly(2026, 3, 5));
        filter.EarliestDateTo.Should().Be(new DateOnly(2026, 3, 2));
        filter.LatestDateTo.Should().Be(new DateOnly(2026, 3, 10));
        changed.Should().Contain([nameof(filter.LatestDateFrom), nameof(filter.EarliestDateTo), nameof(filter.LatestDateTo)]);
    }

    /// <summary>
    /// Verifies the bounds always hold the chosen days, even ones no calendar would offer, because a calendar cannot
    /// show a selection outside its bounds.
    /// </summary>
    [Fact]
    public void DayBounds_DaysOutOfOrderOrAhead_StillHoldTheChosenDays()
    {
        var filter = new SearchFilterViewModel(new Clock { Now = new DateTimeOffset(2026, 3, 10, 12, 0, 0, TimeSpan.Zero) })
        {
            DateFrom = new DateOnly(2026, 3, 20),
            DateTo = new DateOnly(2026, 3, 15),
        };

        filter.LatestDateFrom.Should().Be(new DateOnly(2026, 3, 20));
        filter.EarliestDateTo.Should().Be(new DateOnly(2026, 3, 15));
        filter.LatestDateTo.Should().Be(new DateOnly(2026, 3, 15));
        filter.HasInvalidDateRange.Should().BeTrue();
    }

    /// <summary>
    /// Verifies today moves on when it is read again, as in an application running overnight.
    /// </summary>
    /// <param name="expand">Whether showing the conditions reads it, instead of an explicit refresh.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DayBounds_NextDay_FollowAfterRefresh(bool expand)
    {
        var clock = new Clock { Now = new DateTimeOffset(2026, 3, 10, 23, 0, 0, TimeSpan.Zero) };
        var filter = new SearchFilterViewModel(clock);
        clock.Now = clock.Now.AddHours(2);

        if (expand)
        {
            filter.IsExpanded = true;
        }
        else
        {
            filter.RefreshToday();
        }

        filter.LatestDateTo.Should().Be(new DateOnly(2026, 3, 11));
    }

    /// <summary>
    /// Verifies each day can be removed, and hiding the conditions keeps them.
    /// </summary>
    [Fact]
    public void Commands_ClearDaysAndCollapse_ChangeOnlyWhatTheySay()
    {
        var filter = new SearchFilterViewModel
        {
            IsExpanded = true,
            Subject = "report",
            DateFrom = new DateOnly(2026, 3, 1),
            DateTo = new DateOnly(2026, 3, 2),
        };

        filter.ClearDateFromCommand.Execute(null);

        filter.DateFrom.Should().BeNull();
        filter.DateTo.Should().Be(new DateOnly(2026, 3, 2));

        filter.ClearDateToCommand.Execute(null);
        filter.CollapseCommand.Execute(null);

        filter.DateTo.Should().BeNull();
        filter.IsExpanded.Should().BeFalse();
        filter.Subject.Should().Be("report");
    }

    /// <summary>
    /// Verifies the converter maps days to picker dates and back, including no selection.
    /// </summary>
    [Fact]
    public void DateOnlyConverter_BothDirections_RoundTrips()
    {
        var day = new DateOnly(2026, 3, 1);

        var date = DateOnlyConverter.Instance.Convert(day, typeof(object), null, CultureInfo.InvariantCulture);
        var back = DateOnlyConverter.Instance.ConvertBack(date, typeof(object), null, CultureInfo.InvariantCulture);

        back.Should().Be(day);
        DateOnlyConverter.Instance.Convert(null, typeof(object), null, CultureInfo.InvariantCulture).Should().BeNull();
        DateOnlyConverter.Instance.ConvertBack(null, typeof(object), null, CultureInfo.InvariantCulture).Should().BeNull();
    }

    /// <summary>
    /// A clock in UTC that shows the time set on it.
    /// </summary>
    private sealed class Clock : TimeProvider
    {
        /// <summary>
        /// Gets or sets the current time.
        /// </summary>
        public DateTimeOffset Now { get; set; }

        /// <inheritdoc />
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        /// <inheritdoc />
        public override DateTimeOffset GetUtcNow()
        {
            return Now;
        }
    }
}
