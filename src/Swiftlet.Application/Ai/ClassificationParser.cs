using System.Text.Json;
using Swiftlet.Domain.Labels;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Application.Ai;

/// <summary>
/// Reads the classification a model answered with. Models often wrap the JSON in other text, and what they name is not
/// trusted: only existing labels and a few well-formed new label names come out.
/// </summary>
public static class ClassificationParser
{
    /// <summary>
    /// The most new label names accepted for one message, not counting the preset <see cref="StatusLabel"/> ones a model
    /// chooses by key in <c>"flags"</c>. A status label with that name in any language is attached when it exists (so a
    /// change of the interface language does not create a second one), and otherwise its name in the interface language
    /// is proposed like any new label.
    /// </summary>
    public const int MaxNewLabels = 1;

    /// <summary>
    /// Reads an answer.
    /// </summary>
    /// <param name="answer">The text of the model.</param>
    /// <param name="labels">The existing labels.</param>
    /// <param name="language">The language of the interface, which names a new "important" label.</param>
    /// <returns>
    /// The suggested label identifiers and names of labels that do not exist yet; both empty when the answer cannot be
    /// read.
    /// </returns>
    public static (IReadOnlyList<Guid> LabelIds, IReadOnlyList<string> NewLabelNames) Parse(
        string answer,
        IReadOnlyList<Label> labels,
        AiLanguage language = AiLanguage.English)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(labels);
        var end = answer.LastIndexOf('}');

        // Each opening brace is tried, because text before the JSON may contain braces too.
        for (var start = answer.IndexOf('{'); start >= 0 && start < end; start = answer.IndexOf('{', start + 1))
        {
            try
            {
                using var document = JsonDocument.Parse(answer.AsMemory(start, end - start + 1));
                return Read(document.RootElement, labels, language);
            }
            catch (JsonException)
            {
                // Not the start of the JSON; try the next brace.
            }
        }

        return ([], []);
    }

    /// <summary>
    /// Takes the known values out of the JSON object.
    /// </summary>
    /// <param name="root">The object.</param>
    /// <param name="labels">The existing labels.</param>
    /// <param name="language">The language of the interface.</param>
    /// <returns>The suggestion.</returns>
    private static (IReadOnlyList<Guid> LabelIds, IReadOnlyList<string> NewLabelNames) Read(
        JsonElement root,
        IReadOnlyList<Label> labels,
        AiLanguage language)
    {
        var ids = new List<Guid>();
        if (root.TryGetProperty("labels", out var names) && names.ValueKind == JsonValueKind.Array)
        {
            var wanted = names.EnumerateArray()
                .Where(n => n.ValueKind == JsonValueKind.String)
                .Select(n => n.GetString()!.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            ids = [.. labels.Where(l => wanted.Contains(l.Name)).Select(l => l.Id)];
        }

        var newNames = new List<string>();
        if (root.TryGetProperty("newLabels", out var proposed) && proposed.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in proposed.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.String))
            {
                var name = NormalizeNewName(entry.GetString()!);
                if (name is null)
                {
                    continue;
                }

                // A model sometimes proposes a label that exists; that is a plain choice of the existing one.
                var known = labels.FirstOrDefault(
                    l => string.Equals(LabelPath.Normalize(l.Name), name, StringComparison.OrdinalIgnoreCase));
                if (known is not null)
                {
                    if (!ids.Contains(known.Id))
                    {
                        ids.Add(known.Id);
                    }
                }
                else if (newNames.Count < MaxNewLabels && !newNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    newNames.Add(name);
                }
            }
        }

        if (root.TryGetProperty("flags", out var flags) && flags.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in flags.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.String))
            {
                // Only the keys of the preset labels count; anything else the model made up is ignored.
                if (StatusLabel.FromKey(entry.GetString()!) is not { } status)
                {
                    continue;
                }

                var known = labels.FirstOrDefault(l => status.HasName(LabelPath.Normalize(l.Name)));
                if (known is not null)
                {
                    if (!ids.Contains(known.Id))
                    {
                        ids.Add(known.Id);
                    }
                }
                else if (!newNames.Any(status.HasName))
                {
                    newNames.Add(status.NameIn(language));
                }
            }
        }

        return (ids, newNames);
    }

    /// <summary>
    /// Checks a proposed label name the way a label is stored.
    /// </summary>
    /// <param name="raw">The name the model gave.</param>
    /// <returns>The normalized name, or <see langword="null"/> when it is empty, too long or has control characters.</returns>
    private static string? NormalizeNewName(string raw)
    {
        // A name made of separators only has no level to name.
        if (string.IsNullOrWhiteSpace(raw.Replace(LabelPath.Separator, ' ')) || raw.Any(char.IsControl))
        {
            return null;
        }

        var name = LabelPath.Normalize(raw);
        return name.Length is > 0 and <= Label.MaxNameLength ? name : null;
    }
}
