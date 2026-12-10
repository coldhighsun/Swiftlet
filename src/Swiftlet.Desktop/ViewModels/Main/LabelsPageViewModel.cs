using System.Globalization;
using System.Windows.Input;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using Swiftlet.Desktop.Localization;

namespace Swiftlet.Desktop.ViewModels.Main;

/// <summary>
/// One label as listed on the labels page.
/// </summary>
/// <param name="Node">The label node; the row selects it.</param>
/// <param name="Name">The last level of the label name; the full name is the node's path.</param>
/// <param name="Levels">The number of levels above the label, for the indentation.</param>
/// <param name="Total">The number of messages carrying the label.</param>
/// <param name="Unread">The number of those that are unread.</param>
/// <param name="CountsTip">The full description of both counts, shown as a tooltip.</param>
public sealed record LabelPageRow(LabelNodeViewModel Node, string Name, int Levels, string Total, string Unread, string CountsTip)
{
    /// <summary>
    /// Gets the margin that indents the label below its parents.
    /// </summary>
    public Thickness Indent => new(Levels * 16, 0, 0, 0);

    /// <summary>
    /// Gets a value indicating whether the label has unread messages, which makes its name bold.
    /// </summary>
    public bool HasUnread => Node.HasUnread;

    /// <summary>
    /// Gets the name screen readers announce: the full label path followed by the description of both counts.
    /// </summary>
    public string AutomationName => $"{Node.Path}, {CountsTip}";
}

/// <summary>
/// The overview page of the "Labels" node: how many labels there are, how many messages carry one and how many of those
/// are unread, and every label with its counts. The counts are those of the tree nodes, so <see cref="Refresh"/> updates
/// the whole page.
/// </summary>
/// <param name="section">The "Labels" node of the tree.</param>
/// <param name="localizer">The localizer.</param>
/// <param name="manageCommand">Opens the label manager.</param>
/// <param name="selectCommand">Selects a label node in the tree; takes the node.</param>
public sealed class LabelsPageViewModel(
    LabelSectionNodeViewModel section,
    ILocalizer localizer,
    ICommand manageCommand,
    ICommand selectCommand) : ObservableObject
{
    /// <summary>
    /// Gets the "Labels" node.
    /// </summary>
    public LabelSectionNodeViewModel Section { get; } = section;

    /// <summary>
    /// Gets the command opening the label manager.
    /// </summary>
    public ICommand ManageCommand { get; } = manageCommand;

    /// <summary>
    /// Gets the command selecting a label node; its parameter is the node.
    /// </summary>
    public ICommand SelectCommand { get; } = selectCommand;

    /// <summary>
    /// Gets the number of labels.
    /// </summary>
    public int LabelCount => LabelTreeBuilder.Labels(Section).Count();

    /// <summary>
    /// Gets a value indicating whether there is no label yet.
    /// </summary>
    public bool IsEmpty => LabelCount == 0;

    /// <summary>
    /// Gets a value indicating whether there is at least one label.
    /// </summary>
    public bool HasLabels => LabelCount > 0;

    /// <summary>
    /// Gets the sentence under the title.
    /// </summary>
    public string SummaryText => localizer["LabelsPage_Summary"];

    /// <summary>
    /// Gets the number of labels as text.
    /// </summary>
    public string LabelCountText => Format(LabelCount);

    /// <summary>
    /// Gets the number of messages carrying a label, each counted once.
    /// </summary>
    public string MessageCountText => Format(Section.TotalCount);

    /// <summary>
    /// Gets the number of unread messages carrying a label, each counted once.
    /// </summary>
    public string UnreadCountText => Format(Section.UnreadCount);

    /// <summary>
    /// Gets the labels with their counts, in the order of the tree.
    /// </summary>
    public IReadOnlyList<LabelPageRow> Rows =>
    [
        .. LabelTreeBuilder.Labels(Section).Select(n => new LabelPageRow(
            n,
            n.DisplayName,
            LabelTreeBuilder.Split(n.Path).Count - 1,
            Format(n.TotalCount),
            Format(n.UnreadCount),
            localizer.Format("LabelsPage_CountsTip", Format(n.UnreadCount), Format(n.TotalCount)))),
    ];

    /// <summary>
    /// Re-reads every value, after the labels, their counts or the UI language changed.
    /// </summary>
    public void Refresh()
    {
        // An empty name tells the bindings that every property may have changed.
        OnPropertyChanged(string.Empty);
    }

    /// <summary>
    /// Formats a count.
    /// </summary>
    /// <param name="count">The count.</param>
    /// <returns>The text.</returns>
    private static string Format(int count)
    {
        return count.ToString(CultureInfo.InvariantCulture);
    }
}
