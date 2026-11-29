using AwesomeAssertions;
using Swiftlet.Domain.Labels;

namespace Swiftlet.Domain.Tests;

/// <summary>
/// Tests for <see cref="LabelPath"/>.
/// </summary>
public class LabelPathTests
{
    /// <summary>
    /// Verifies a name is split into its levels with blanks and empty levels dropped.
    /// </summary>
    [Fact]
    public void Split_SloppyName_DropsBlanksAndEmptyLevels()
    {
        LabelPath.Split("/ Work / Projects//A ").Should().Equal("Work", "Projects", "A");
    }

    /// <summary>
    /// Verifies a name made only of separators stays one level so it is never lost.
    /// </summary>
    [Fact]
    public void Split_OnlySeparators_KeepsTheName()
    {
        LabelPath.Split("//").Should().Equal("//");
    }

    /// <summary>
    /// Verifies the path joins the levels with the separator.
    /// </summary>
    [Fact]
    public void Normalize_SloppyName_JoinsLevels()
    {
        LabelPath.Normalize("Work /  A").Should().Be("Work/A");
    }

    /// <summary>
    /// Verifies a path lies under itself and under its prefix, but not under a longer sibling name.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="prefix">The prefix.</param>
    /// <param name="expected">Whether the path is the prefix or below it.</param>
    [Theory]
    [InlineData("Work", "Work", true)]
    [InlineData("Work/A", "Work", true)]
    [InlineData("Work/A/B", "Work/A", true)]
    [InlineData("Workshop", "Work", false)]
    [InlineData("Workshop/A", "Work", false)]
    [InlineData("Wor", "Work", false)]
    [InlineData("work/A", "Work", false)]
    public void IsUnder_Path_MatchesWholeLevelsOnly(string path, string prefix, bool expected)
    {
        LabelPath.IsUnder(path, prefix).Should().Be(expected);
    }
}
