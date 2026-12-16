using AwesomeAssertions;
using Swiftlet.Application.Messages;

namespace Swiftlet.Application.Tests;

/// <summary>
/// Tests for <see cref="MessageRemovals"/>.
/// </summary>
public class MessageRemovalsTests
{
    /// <summary>
    /// Verifies a report cancels the token of the watched message and no other.
    /// </summary>
    [Fact]
    public void Report_WatchedMessage_CancelsOnlyThatToken()
    {
        var removals = new MessageRemovals();
        var gone = Guid.NewGuid();
        using var goneLease = removals.Watch(gone);
        using var otherLease = removals.Watch(Guid.NewGuid());

        removals.Report([gone]);

        goneLease.Token.IsCancellationRequested.Should().BeTrue();
        otherLease.Token.IsCancellationRequested.Should().BeFalse();
    }

    /// <summary>
    /// Verifies two watchers of one message are both cancelled.
    /// </summary>
    [Fact]
    public void Report_TwoWatchers_CancelsBoth()
    {
        var removals = new MessageRemovals();
        var id = Guid.NewGuid();
        using var first = removals.Watch(id);
        using var second = removals.Watch(id);

        removals.Report([id]);

        first.Token.IsCancellationRequested.Should().BeTrue();
        second.Token.IsCancellationRequested.Should().BeTrue();
    }

    /// <summary>
    /// Verifies released and reported watches leave nothing behind.
    /// </summary>
    [Fact]
    public void Dispose_AndReport_LeaveNothingWatched()
    {
        var removals = new MessageRemovals();
        var kept = Guid.NewGuid();
        var reported = Guid.NewGuid();
        removals.Watch(kept).Dispose();
        var lease = removals.Watch(reported);

        removals.Report([reported]);
        lease.Dispose();

        removals.WatchedCount.Should().Be(0);
    }

    /// <summary>
    /// Verifies a report about a message nobody watches is harmless.
    /// </summary>
    [Fact]
    public void Report_UnwatchedMessage_DoesNothing()
    {
        var removals = new MessageRemovals();

        var act = () => removals.Report([Guid.NewGuid()]);

        act.Should().NotThrow();
    }
}
