using AwesomeAssertions;
using Swiftlet.Application.Messages;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Application.Tests;

/// <summary>
/// Tests for <see cref="LabelStats"/>.
/// </summary>
public class LabelStatsTests
{
    /// <summary>
    /// The label that carries message one and two.
    /// </summary>
    private static readonly Guid Work = Guid.NewGuid();

    /// <summary>
    /// The label that carries message two and three.
    /// </summary>
    private static readonly Guid Travel = Guid.NewGuid();

    /// <summary>
    /// The first message, unread.
    /// </summary>
    private static readonly Guid One = Guid.NewGuid();

    /// <summary>
    /// The second message, unread, with both labels.
    /// </summary>
    private static readonly Guid Two = Guid.NewGuid();

    /// <summary>
    /// The third message, read.
    /// </summary>
    private static readonly Guid Three = Guid.NewGuid();

    /// <summary>
    /// Creates the stats of the three messages.
    /// </summary>
    /// <returns>The stats.</returns>
    private static LabelStats Create()
    {
        return new LabelStats(
        [
            new LabeledMessageState(Work, One, false),
            new LabeledMessageState(Work, Two, false),
            new LabeledMessageState(Travel, Two, false),
            new LabeledMessageState(Travel, Three, true),
        ]);
    }

    /// <summary>
    /// Verifies a single label counts its own messages.
    /// </summary>
    [Fact]
    public void Count_SingleLabel_CountsItsMessages()
    {
        var count = Create().Count(Work);

        count.Should().Be(new LabelCount(2, 2));
    }

    /// <summary>
    /// Verifies a message with two of the labels is counted once.
    /// </summary>
    [Fact]
    public void CountDistinct_MessageWithBothLabels_IsCountedOnce()
    {
        var count = Create().CountDistinct([Work, Travel]);

        count.Should().Be(new LabelCount(3, 2));
    }

    /// <summary>
    /// Verifies a label without messages, and no labels at all, count zero.
    /// </summary>
    [Fact]
    public void CountDistinct_UnknownOrNoLabels_IsZero()
    {
        var stats = Create();

        stats.Count(Guid.NewGuid()).Should().Be(new LabelCount(0, 0));
        stats.CountDistinct([]).Should().Be(new LabelCount(0, 0));
    }
}
