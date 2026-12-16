using AwesomeAssertions;
using Swiftlet.Desktop.Services;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests for <see cref="AiActivityTracker"/>.
/// </summary>
public sealed class AiActivityTrackerTests
{
    /// <summary>
    /// Nothing runs: the text is empty.
    /// </summary>
    [Fact]
    public void Text_NothingRunning_IsEmpty()
    {
        var tracker = new AiActivityTracker(TestLocalizer.English());

        tracker.Text.Should().BeEmpty();
    }

    /// <summary>
    /// A running operation is described with its progress and removed once disposed.
    /// </summary>
    [Fact]
    public void Begin_Classification_ShowsProgressUntilDisposed()
    {
        var tracker = new AiActivityTracker(TestLocalizer.English());
        var changes = 0;
        tracker.Changed += (_, _) => changes++;

        var activity = tracker.Begin(AiActivityKind.Classification, 4);
        activity.Report(1, 4);
        tracker.Text.Should().Be("AI is classifying… 1 of 4 messages");

        activity.Dispose();
        activity.Dispose();

        tracker.Text.Should().BeEmpty();
        changes.Should().Be(3);
    }

    /// <summary>
    /// Different kinds running together are joined; two of one kind show once.
    /// </summary>
    [Fact]
    public void Text_SeveralOperations_AreJoinedOncePerKind()
    {
        var tracker = new AiActivityTracker(TestLocalizer.English());

        using var first = tracker.Begin(AiActivityKind.Summary);
        using var second = tracker.Begin(AiActivityKind.Summary);
        using var translation = tracker.Begin(AiActivityKind.Translation);
        translation.Report(2, 5);

        tracker.Text.Should().Be("AI is summarizing the message… · AI is translating… 2 of 5 parts");
    }
}
