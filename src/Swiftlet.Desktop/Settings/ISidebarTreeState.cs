namespace Swiftlet.Desktop.Settings;

/// <summary>
/// Remembers which parts of the sidebar tree are folded.
/// </summary>
public interface ISidebarTreeState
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

    /// <summary>
    /// Gets a value indicating whether the unified inbox is folded; it is unfolded until the user folds it.
    /// </summary>
    bool IsUnifiedInboxCollapsed { get; }

    /// <summary>
    /// Saves whether the unified inbox is folded.
    /// </summary>
    /// <param name="collapsed"><see langword="true"/> when the node is folded.</param>
    void SetUnifiedInboxCollapsed(bool collapsed);
}
