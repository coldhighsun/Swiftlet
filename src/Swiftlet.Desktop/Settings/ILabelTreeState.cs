namespace Swiftlet.Desktop.Settings;

/// <summary>
/// Remembers which groups of the label tree in the sidebar are folded.
/// </summary>
public interface ILabelTreeState
{
    /// <summary>
    /// Gets the paths of the folded groups; the empty path is the "Labels" section itself, all others are full label paths such as <c>Work/Projects</c>.
    /// </summary>
    IReadOnlySet<string> CollapsedLabelGroups { get; }

    /// <summary>
    /// Saves whether a group is folded.
    /// </summary>
    /// <param name="path">The group path.</param>
    /// <param name="collapsed"><see langword="true"/> when the group is folded.</param>
    void SetLabelGroupCollapsed(string path, bool collapsed);
}
