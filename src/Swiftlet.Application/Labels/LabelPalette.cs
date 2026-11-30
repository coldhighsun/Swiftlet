namespace Swiftlet.Application.Labels;

/// <summary>
/// The colors offered for labels. Labels created without a choice by the user take them in turn.
/// </summary>
public static class LabelPalette
{
    /// <summary>
    /// The preset colors as <c>#RRGGBB</c>.
    /// </summary>
    private static readonly string[] Presets =
    [
        "#E53935", "#FB8C00", "#FDD835", "#43A047", "#00ACC1", "#1E88E5", "#8E24AA", "#D81B60", "#6D4C41", "#757575",
    ];

    /// <summary>
    /// Gets the preset colors.
    /// </summary>
    public static IReadOnlyList<string> Colors => Presets;

    /// <summary>
    /// Gets the color for a position, wrapping around, so labels created one after the other differ.
    /// </summary>
    /// <param name="index">The position, for example the number of labels there are already.</param>
    /// <returns>The color.</returns>
    public static string ColorAt(int index)
    {
        return Presets[(int)((uint)index % (uint)Presets.Length)];
    }
}
