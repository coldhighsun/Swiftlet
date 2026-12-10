using Swiftlet.Domain.Labels;

namespace Swiftlet.Desktop.ViewModels.Main;

/// <summary>
/// Builds the label tree of the sidebar: a slash in a label name makes the part before it a parent, so
/// <c>Work/Projects/A</c> sits below <c>Work/Projects</c> below <c>Work</c>.
/// </summary>
public static class LabelTreeBuilder
{
    /// <summary>
    /// The character that separates the levels of a label name.
    /// </summary>
    public const char Separator = LabelPath.Separator;

    /// <summary>
    /// Splits a label name into its levels; see <see cref="LabelPath.Split"/>.
    /// </summary>
    /// <param name="name">The label name.</param>
    /// <returns>The levels.</returns>
    public static IReadOnlyList<string> Split(string name)
    {
        return LabelPath.Split(name);
    }

    /// <summary>
    /// Gets the path of a label name; see <see cref="LabelPath.Normalize"/>.
    /// </summary>
    /// <param name="name">The label name.</param>
    /// <returns>The path.</returns>
    public static string Normalize(string name)
    {
        return LabelPath.Normalize(name);
    }

    /// <summary>
    /// Builds the tree below one "Labels" section node.
    /// </summary>
    /// <param name="labels">The labels.</param>
    /// <param name="sectionTitle">The text of the section node.</param>
    /// <param name="collapsed">The paths of the folded nodes; the empty path is the section.</param>
    /// <returns>The section node, holding every label.</returns>
    public static LabelSectionNodeViewModel Build(IReadOnlyList<Label> labels, string sectionTitle, IReadOnlySet<string> collapsed)
    {
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(collapsed);

        var root = new LabelSectionNodeViewModel(sectionTitle);
        var nodes = new Dictionary<string, LabelTreeNode>(StringComparer.Ordinal) { [string.Empty] = root };

        // Shallow labels first, so a label that is also the parent of others exists before its children look for it.
        foreach (var label in labels.OrderBy(l => Split(l.Name).Count))
        {
            var node = new LabelNodeViewModel(label);
            var levels = Split(label.Name);
            var parent = (LabelTreeNode)root;
            for (var depth = 1; depth < levels.Count; depth++)
            {
                var path = string.Join(Separator, levels.Take(depth));
                if (!nodes.TryGetValue(path, out var ancestor))
                {
                    ancestor = new LabelGroupNodeViewModel(path);
                    nodes[path] = ancestor;
                    parent.Children.Add(ancestor);
                }

                parent = ancestor;
            }

            nodes.TryAdd(node.Path, node);
            parent.Children.Add(node);
        }

        Arrange(root, collapsed);
        return root;
    }

    /// <summary>
    /// Sorts the children of a node by their saved order (a group counts as its lowest label), then by name, does the
    /// same below them, and applies the folded state.
    /// </summary>
    /// <param name="node">The node.</param>
    /// <param name="collapsed">The paths of the folded nodes.</param>
    private static void Arrange(LabelTreeNode node, IReadOnlySet<string> collapsed)
    {
        node.SetExpandedSilently(!collapsed.Contains(node.Path));
        var sorted = node.Children
            .OrderBy(SortKey)
            .ThenBy(c => c.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        node.Children.Clear();
        foreach (var child in sorted)
        {
            node.Children.Add(child);
            Arrange(child, collapsed);
        }
    }

    /// <summary>
    /// Gets the position used to sort a node among its siblings: the order of a label, or the lowest order of any label
    /// below a group, which has none of its own.
    /// </summary>
    /// <param name="node">The node.</param>
    /// <returns>The sort position.</returns>
    private static int SortKey(LabelTreeNode node)
    {
        return Labels(node).Select(l => l.Label.SortOrder).DefaultIfEmpty(int.MaxValue).Min();
    }

    /// <summary>
    /// Finds the node that holds a label node as a child.
    /// </summary>
    /// <param name="start">The node to search from.</param>
    /// <param name="node">The label node.</param>
    /// <returns>The parent, or <see langword="null"/> when the node is not below <paramref name="start"/>.</returns>
    public static LabelTreeNode? FindParent(LabelTreeNode start, LabelTreeNode node)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(node);
        foreach (var child in start.Children)
        {
            if (ReferenceEquals(child, node))
            {
                return start;
            }

            if (FindParent(child, node) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// Lists every label node of a tree, depth first.
    /// </summary>
    /// <param name="node">The node to start at.</param>
    /// <returns>The label nodes below and including <paramref name="node"/>.</returns>
    public static IEnumerable<LabelNodeViewModel> Labels(LabelTreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node is LabelNodeViewModel self)
        {
            yield return self;
        }

        foreach (var child in node.Children)
        {
            foreach (var label in Labels(child))
            {
                yield return label;
            }
        }
    }
}
