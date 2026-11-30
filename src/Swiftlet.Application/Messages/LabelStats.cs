using Swiftlet.Domain.Messages;

namespace Swiftlet.Application.Messages;

/// <summary>
/// How many messages a set of labels covers.
/// </summary>
/// <param name="Total">The number of distinct messages.</param>
/// <param name="Unread">The number of those that are unread.</param>
public readonly record struct LabelCount(int Total, int Unread);

/// <summary>
/// The message counts of the labels, built from the label links of the cached messages. A message carrying several
/// labels is counted once by <see cref="CountDistinct"/>.
/// </summary>
public sealed class LabelStats
{
    /// <summary>
    /// The links of each label.
    /// </summary>
    private readonly Dictionary<Guid, List<LabeledMessageState>> _byLabel;

    /// <summary>
    /// Initializes a new instance of the <see cref="LabelStats"/> class.
    /// </summary>
    /// <param name="links">Every label link with its message's read state.</param>
    public LabelStats(IEnumerable<LabeledMessageState> links)
    {
        ArgumentNullException.ThrowIfNull(links);
        _byLabel = links.GroupBy(l => l.LabelId).ToDictionary(g => g.Key, g => g.ToList());
    }

    /// <summary>
    /// Counts the messages of one label.
    /// </summary>
    /// <param name="labelId">The label.</param>
    /// <returns>The counts; zero for a label without messages.</returns>
    public LabelCount Count(Guid labelId)
    {
        return CountDistinct([labelId]);
    }

    /// <summary>
    /// Counts the messages carrying at least one of the labels, each message once.
    /// </summary>
    /// <param name="labelIds">The labels, for example every label below a group.</param>
    /// <returns>The counts.</returns>
    public LabelCount CountDistinct(IEnumerable<Guid> labelIds)
    {
        ArgumentNullException.ThrowIfNull(labelIds);
        var seen = new Dictionary<Guid, bool>();
        foreach (var labelId in labelIds)
        {
            if (!_byLabel.TryGetValue(labelId, out var links))
            {
                continue;
            }

            foreach (var link in links)
            {
                seen[link.MessageId] = link.IsRead;
            }
        }

        return new LabelCount(seen.Count, seen.Count(s => !s.Value));
    }
}
