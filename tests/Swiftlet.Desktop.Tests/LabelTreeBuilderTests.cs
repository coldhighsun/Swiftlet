using AwesomeAssertions;
using Swiftlet.Desktop.ViewModels.Main;
using Swiftlet.Domain.Labels;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests for <see cref="LabelTreeBuilder"/>.
/// </summary>
public sealed class LabelTreeBuilderTests
{
    /// <summary>
    /// Creates labels from names.
    /// </summary>
    /// <param name="names">The names.</param>
    /// <returns>The labels.</returns>
    private static List<Label> Make(params string[] names)
    {
        return [.. names.Select(n => Label.Create(n, "#E53935"))];
    }

    /// <summary>
    /// Names without slash stay at the top level.
    /// </summary>
    [Fact]
    public void Build_PlainNames_AreTopLevel()
    {
        var root = LabelTreeBuilder.Build(Make("b", "a"), "Labels", new HashSet<string>());

        root.DisplayName.Should().Be("Labels");
        root.Children.Select(c => c.DisplayName).Should().Equal("a", "b");
        root.Children.Should().AllBeOfType<LabelNodeViewModel>();
    }

    /// <summary>
    /// A prefix that is no label becomes a group.
    /// </summary>
    [Fact]
    public void Build_PrefixWithoutLabel_BecomesGroup()
    {
        var root = LabelTreeBuilder.Build(Make("Work/Projects/A"), "Labels", new HashSet<string>());

        var work = root.Children.Single().Should().BeOfType<LabelGroupNodeViewModel>().Which;
        work.Path.Should().Be("Work");
        var projects = work.Children.Single().Should().BeOfType<LabelGroupNodeViewModel>().Which;
        projects.Path.Should().Be("Work/Projects");
        projects.Children.Single().Should().BeOfType<LabelNodeViewModel>().Which.DisplayName.Should().Be("A");
    }

    /// <summary>
    /// A prefix that is also a label is that label's node, whatever the order of the input.
    /// </summary>
    [Fact]
    public void Build_PrefixIsLabel_LabelBecomesParent()
    {
        var root = LabelTreeBuilder.Build(Make("Work/A", "Work"), "Labels", new HashSet<string>());

        var work = root.Children.Single().Should().BeOfType<LabelNodeViewModel>().Which;
        work.Name.Should().Be("Work");
        work.Children.Single().DisplayName.Should().Be("A");
    }

    /// <summary>
    /// Blanks around levels and empty levels are ignored.
    /// </summary>
    [Fact]
    public void Build_SloppySlashes_AreNormalized()
    {
        var root = LabelTreeBuilder.Build(Make("/Work /  A/", "Work/B"), "Labels", new HashSet<string>());

        var work = root.Children.Single();
        work.Path.Should().Be("Work");
        work.Children.Select(c => c.DisplayName).Should().Equal("A", "B");
    }

    /// <summary>
    /// A name made only of slashes still gets a node.
    /// </summary>
    [Fact]
    public void Build_OnlySlashes_StillListed()
    {
        var root = LabelTreeBuilder.Build(Make("//"), "Labels", new HashSet<string>());

        root.Children.Should().ContainSingle();
    }

    /// <summary>
    /// Folded paths are applied, the section included.
    /// </summary>
    [Fact]
    public void Build_CollapsedPaths_AreFolded()
    {
        var root = LabelTreeBuilder.Build(Make("Work/A", "Home/B"), "Labels", new HashSet<string> { "Work", string.Empty });

        root.IsExpanded.Should().BeFalse();
        root.Children.Single(c => c.Path == "Work").IsExpanded.Should().BeFalse();
        root.Children.Single(c => c.Path == "Home").IsExpanded.Should().BeTrue();
    }

    /// <summary>
    /// Labels lists label nodes at every depth.
    /// </summary>
    [Fact]
    public void Labels_NestedTree_ListsEveryLabelNode()
    {
        var root = LabelTreeBuilder.Build(Make("Work", "Work/A", "Other/B"), "Labels", new HashSet<string>());

        LabelTreeBuilder.Labels(root).Select(n => n.Name).Should().BeEquivalentTo("Work", "Work/A", "Other/B");
    }

    /// <summary>
    /// The saved order wins over the name among the nodes of a level.
    /// </summary>
    [Fact]
    public void Build_SortOrder_WinsOverName()
    {
        var labels = Make("a", "b", "c");
        labels[2].MoveTo(0);
        labels[0].MoveTo(1);
        labels[1].MoveTo(2);

        var root = LabelTreeBuilder.Build(labels, "Labels", new HashSet<string>());

        root.Children.Select(c => c.DisplayName).Should().Equal("c", "a", "b");
    }

    /// <summary>
    /// A group takes the position of its lowest label, and the order below a parent is kept separately.
    /// </summary>
    [Fact]
    public void Build_GroupAndChildren_FollowSortOrder()
    {
        var labels = Make("Work/y", "Work/x", "Home");
        labels[2].MoveTo(0);
        labels[0].MoveTo(1);
        labels[1].MoveTo(2);

        var root = LabelTreeBuilder.Build(labels, "Labels", new HashSet<string>());

        root.Children.Select(c => c.DisplayName).Should().Equal("Home", "Work");
        root.Children[1].Children.Select(c => c.DisplayName).Should().Equal("y", "x");
    }
}
