namespace Swiftlet.Domain.Labels;

/// <summary>
/// The levels of a label name: a slash makes the part before it a parent, so <c>Work/Projects/A</c> sits below
/// <c>Work/Projects</c> below <c>Work</c>. The name stays a plain string; nothing is stored for the levels.
/// </summary>
public static class LabelPath
{
    /// <summary>
    /// The character that separates the levels of a label name.
    /// </summary>
    public const char Separator = '/';

    /// <summary>
    /// Splits a label name into its levels; blanks around a level and empty levels are dropped.
    /// </summary>
    /// <param name="name">The label name.</param>
    /// <returns>The levels; the whole trimmed name as the only level when it has no usable level.</returns>
    public static IReadOnlyList<string> Split(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var parts = name.Split(Separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length > 0 ? parts : [name.Trim()];
    }

    /// <summary>
    /// Gets the path of a label name: its levels joined by the separator.
    /// </summary>
    /// <param name="name">The label name.</param>
    /// <returns>The path.</returns>
    public static string Normalize(string name)
    {
        return string.Join(Separator, Split(name));
    }

    /// <summary>
    /// Tells whether a path is the prefix itself or lies below it. <c>Work</c> does not contain <c>Workshop</c>.
    /// </summary>
    /// <param name="path">The normalized path to test.</param>
    /// <param name="prefix">The normalized prefix, a label or a group.</param>
    /// <returns><see langword="true"/> when <paramref name="path"/> equals the prefix or starts with it followed by a separator.</returns>
    public static bool IsUnder(string path, string prefix)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(prefix);
        return string.Equals(path, prefix, StringComparison.Ordinal)
            || (path.Length > prefix.Length && path[prefix.Length] == Separator && path.StartsWith(prefix, StringComparison.Ordinal));
    }
}
