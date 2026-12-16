using AwesomeAssertions;
using Swiftlet.Application.Queries;
using Swiftlet.Application.Sync;
using Swiftlet.Desktop.Hosting;
using Swiftlet.Desktop.Services;
using Swiftlet.Desktop.ViewModels;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests for the macOS Dock badge and bounce.
/// </summary>
public class MacDockIndicatorTests
{
    /// <summary>
    /// Verifies the badge text for the counts.
    /// </summary>
    /// <param name="unread">The count.</param>
    /// <param name="expected">The text.</param>
    [Theory]
    [InlineData(0, null)]
    [InlineData(-1, null)]
    [InlineData(3, "3")]
    [InlineData(999, "999")]
    [InlineData(1000, "999+")]
    public void BadgeText_Count_IsFormatted(int unread, string? expected)
    {
        MacDockIndicator.BadgeText(unread).Should().Be(expected);
    }

    /// <summary>
    /// Verifies the badge follows the unread inbox count and is removed on dispose.
    /// </summary>
    /// <returns>A task that completes when the test is done.</returns>
    [Fact]
    public async Task Badge_UnreadChanges_FollowsCountUntilDisposed()
    {
        var scenario = new MainWindowViewModelTests.Scenario();
        using var tray = new TrayViewModel(scenario.ViewModel, scenario.Localizer, new FakeAppSettings(), () => { }, () => { });
        var tile = new FakeDockTile();
        var indicator = new MacDockIndicator(tray, new FakeSyncEvents(), new FakeUiThread(), tile);
        tile.Badge.Should().BeNull();

        scenario.Dispatcher.On<GetUnreadCountsQuery>(_ => (IReadOnlyDictionary<Guid, int>)new Dictionary<Guid, int>
        {
            [scenario.Inbox.Id] = 3,
        });
        await scenario.StartAsync();
        tile.Badge.Should().Be("3");

        scenario.Dispatcher.On<GetUnreadCountsQuery>(_ => (IReadOnlyDictionary<Guid, int>)new Dictionary<Guid, int>());
        await scenario.ViewModel.RefreshAsync();
        await scenario.ViewModel.WhenIdleAsync();
        tile.Badge.Should().BeNull();

        scenario.Dispatcher.On<GetUnreadCountsQuery>(_ => (IReadOnlyDictionary<Guid, int>)new Dictionary<Guid, int>
        {
            [scenario.Inbox.Id] = 2,
        });
        await scenario.ViewModel.RefreshAsync();
        await scenario.ViewModel.WhenIdleAsync();
        tile.Badge.Should().Be("2");

        indicator.Dispose();
        tile.Badge.Should().BeNull();

        scenario.Dispatcher.On<GetUnreadCountsQuery>(_ => (IReadOnlyDictionary<Guid, int>)new Dictionary<Guid, int>
        {
            [scenario.Inbox.Id] = 5,
        });
        await scenario.ViewModel.RefreshAsync();
        await scenario.ViewModel.WhenIdleAsync();
        tile.Badge.Should().BeNull("a disposed indicator no longer follows the count");
    }

    /// <summary>
    /// Verifies every arrival bounces the icon once, and none after dispose.
    /// </summary>
    [Fact]
    public void NewMail_Arrives_BouncesOnceUntilDisposed()
    {
        var scenario = new MainWindowViewModelTests.Scenario();
        using var tray = new TrayViewModel(scenario.ViewModel, scenario.Localizer, new FakeAppSettings(), () => { }, () => { });
        var events = new FakeSyncEvents();
        var tile = new FakeDockTile();
        var indicator = new MacDockIndicator(tray, events, new FakeUiThread(), tile);

        events.RaiseNewMail(Arrival());
        tile.Bounces.Should().Be(1);

        indicator.Dispose();
        events.RaiseNewMail(Arrival());
        tile.Bounces.Should().Be(1);
    }

    /// <summary>
    /// Verifies a marshaller that fails while the application ends does not leak an exception.
    /// </summary>
    [Fact]
    public void NewMail_UiThreadFails_IsSwallowed()
    {
        var scenario = new MainWindowViewModelTests.Scenario();
        using var tray = new TrayViewModel(scenario.ViewModel, scenario.Localizer, new FakeAppSettings(), () => { }, () => { });
        var events = new FakeSyncEvents();
        var tile = new FakeDockTile();
        var uiThread = new FakeUiThread { FailuresRemaining = 1 };
        using var indicator = new MacDockIndicator(tray, events, uiThread, tile);

        var raise = () => events.RaiseNewMail(Arrival());

        raise.Should().NotThrow();
        tile.Bounces.Should().Be(0);
    }

    /// <summary>
    /// Creates an arrival of one message.
    /// </summary>
    /// <returns>The event data.</returns>
    private static NewMailEventArgs Arrival()
    {
        return new NewMailEventArgs(
            Guid.NewGuid(),
            "me@example.com",
            [new NewMailSummary("Alice", "alice@example.com", "Hello", DateTimeOffset.UnixEpoch, Guid.NewGuid(), Guid.NewGuid(), "Text")]);
    }

    /// <summary>
    /// A Dock tile that records what it was asked.
    /// </summary>
    private sealed class FakeDockTile : IDockTile
    {
        /// <summary>
        /// Gets every badge that was set, in order.
        /// </summary>
        public List<string?> Badges { get; } = [];

        /// <summary>
        /// Gets the badge shown now.
        /// </summary>
        public string? Badge => Badges.Count == 0 ? null : Badges[^1];

        /// <summary>
        /// Gets how often the icon was asked to bounce.
        /// </summary>
        public int Bounces { get; private set; }

        /// <inheritdoc />
        public void SetBadge(string? label)
        {
            Badges.Add(label);
        }

        /// <inheritdoc />
        public void RequestAttention()
        {
            Bounces++;
        }
    }
}
