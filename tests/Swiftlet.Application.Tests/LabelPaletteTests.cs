using AwesomeAssertions;
using Swiftlet.Application.Labels;
using Swiftlet.Domain.Labels;

namespace Swiftlet.Application.Tests;

/// <summary>
/// Tests <see cref="LabelPalette"/>.
/// </summary>
public sealed class LabelPaletteTests
{
    /// <summary>
    /// Every preset is a color a label accepts.
    /// </summary>
    [Fact]
    public void Colors_AllPresets_AreValidLabelColors()
    {
        LabelPalette.Colors.Should().NotBeEmpty().And.OnlyHaveUniqueItems();

        LabelPalette.Colors.Should().AllSatisfy(color => Label.Create("x", color).Color.Should().Be(color));
    }

    /// <summary>
    /// Positions wrap around, so any count gives a color.
    /// </summary>
    /// <param name="index">The position.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(10)]
    [InlineData(10_007)]
    [InlineData(-1)]
    public void ColorAt_AnyIndex_WrapsAround(int index)
    {
        LabelPalette.Colors.Should().Contain(LabelPalette.ColorAt(index));
        LabelPalette.ColorAt(0).Should().Be(LabelPalette.Colors[0]);
        LabelPalette.ColorAt(LabelPalette.Colors.Count).Should().Be(LabelPalette.Colors[0]);
    }
}
