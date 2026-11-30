using Mediator;
using Microsoft.Extensions.Logging;
using Swiftlet.Application.Labels;
using Swiftlet.Application.Logging;
using Swiftlet.Domain.Labels;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Application.Ai;

/// <summary>
/// What a classification decided for one message.
/// </summary>
/// <param name="AccountId">The account that owns the message.</param>
/// <param name="MessageId">The message identifier.</param>
/// <param name="LabelIds">The existing labels to attach.</param>
/// <param name="NewLabelNames">The names of labels to attach that may not exist yet.</param>
/// <param name="Priority">The priority to set, or <see langword="null"/> to leave it.</param>
public sealed record ClassificationChange(
    Guid AccountId,
    Guid MessageId,
    IReadOnlyList<Guid> LabelIds,
    IReadOnlyList<string> NewLabelNames,
    MessagePriority? Priority);

/// <summary>
/// What applying classifications changed.
/// </summary>
/// <param name="MessagesChanged">How many messages were changed.</param>
/// <param name="LabelsCreated">How many labels were created.</param>
/// <param name="MessagesSkipped">How many messages could not be changed, for example because they are gone.</param>
/// <param name="AccountIds">The accounts that have a changed message.</param>
public sealed record ApplyClassificationResult(
    int MessagesChanged,
    int LabelsCreated,
    int MessagesSkipped,
    IReadOnlyList<Guid> AccountIds);

/// <summary>
/// Applies classifications without asking: attaches the labels, creates the ones named that do not exist yet when
/// allowed, and sets the priorities. Used by the automatic classification of new mail; the classification dialog keeps
/// asking the user and applies its ticked suggestions one by one.
/// </summary>
/// <param name="Changes">What to apply.</param>
/// <param name="AllowCreateLabels">Whether labels that do not exist yet may be created; otherwise their names are ignored.</param>
/// <param name="MaxNewLabels">
/// The most labels this command may create. Names beyond it are ignored, while labels that exist are still attached.
/// </param>
public sealed record ApplyClassificationCommand(
    IReadOnlyList<ClassificationChange> Changes,
    bool AllowCreateLabels,
    int MaxNewLabels = int.MaxValue)
    : ICommand<ApplyClassificationResult>, ILogDetails
{
    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        return $"{Changes.Count} messages, create labels {AllowCreateLabels}, at most {MaxNewLabels}";
    }
}

/// <summary>
/// Handles <see cref="ApplyClassificationCommand"/>.
/// </summary>
/// <param name="messages">The message repository.</param>
/// <param name="labels">The label repository.</param>
/// <param name="logger">The logger; optional.</param>
public sealed class ApplyClassificationCommandHandler(
    IMessageRepository messages,
    ILabelRepository labels,
    ILogger<ApplyClassificationCommandHandler>? logger = null)
    : ICommandHandler<ApplyClassificationCommand, ApplyClassificationResult>
{
    /// <inheritdoc />
    public async ValueTask<ApplyClassificationResult> Handle(
        ApplyClassificationCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var known = new LabelDirectory(await labels.GetAllAsync(cancellationToken));
        var created = 0;
        var changed = 0;
        var skipped = 0;
        HashSet<Guid> accounts = [];

        foreach (var change in command.Changes)
        {
            try
            {
                var message = await messages.GetAsync(change.AccountId, change.MessageId, cancellationToken);
                if (message is null)
                {
                    skipped++;
                    continue;
                }

                var toAttach = new List<Label>();
                foreach (var id in change.LabelIds)
                {
                    if (known.ById(id) is { } label)
                    {
                        toAttach.Add(label);
                    }
                }

                foreach (var name in change.NewLabelNames)
                {
                    if (known.ByName(name) is { } existing)
                    {
                        toAttach.Add(existing);
                    }
                    else if (command.AllowCreateLabels
                        && created < command.MaxNewLabels
                        && await CreateAsync(name, known, cancellationToken) is { } fresh)
                    {
                        created++;
                        toAttach.Add(fresh);
                    }
                }

                var attached = false;
                foreach (var label in toAttach.Where(l => message.Labels.All(a => a.Id != l.Id)))
                {
                    message.AddLabel(label);
                    attached = true;
                }

                if (attached)
                {
                    await messages.SaveLabelsAsync(message, cancellationToken);
                }

                if (change.Priority is { } priority)
                {
                    await messages.SetPriorityAsync(change.AccountId, change.MessageId, priority, cancellationToken);
                }

                if (attached || change.Priority is not null)
                {
                    changed++;
                    accounts.Add(change.AccountId);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One message that cannot be changed, for example because it was deleted meanwhile, must not hold back
                // the others. Names and subjects stay out of the log.
                skipped++;
                logger?.LogWarning(ex, "A classification could not be applied to message {MessageId}", change.MessageId);
            }
        }

        return new ApplyClassificationResult(changed, created, skipped, [.. accounts]);
    }

    /// <summary>
    /// Creates a label, or takes the one that appeared meanwhile.
    /// </summary>
    /// <param name="name">The label name.</param>
    /// <param name="known">The labels, which gets the new one.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The label, or <see langword="null"/> when the name cannot be a label.</returns>
    private async Task<Label?> CreateAsync(string name, LabelDirectory known, CancellationToken cancellationToken)
    {
        Label label;
        try
        {
            label = Label.Create(name, LabelPalette.ColorAt(known.Count));
        }
        catch (ArgumentException)
        {
            // Empty or too long: the parser filters these, but the command can be sent by anyone.
            return null;
        }

        if (await labels.NameExistsAsync(label.Name, null, cancellationToken))
        {
            // Created by someone else since the labels were read; use that one.
            known.Reload(await labels.GetAllAsync(cancellationToken));
            return known.ByName(label.Name);
        }

        await labels.AddAsync(label, cancellationToken);
        known.Add(label);
        return label;
    }

    /// <summary>
    /// The labels known during one run, found by identifier or by normalized name.
    /// </summary>
    private sealed class LabelDirectory
    {
        /// <summary>
        /// The labels by identifier.
        /// </summary>
        private readonly Dictionary<Guid, Label> _byId = [];

        /// <summary>
        /// The labels by normalized name, ignoring case.
        /// </summary>
        private readonly Dictionary<string, Label> _byName = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Initializes a new instance of the <see cref="LabelDirectory"/> class.
        /// </summary>
        /// <param name="all">The labels.</param>
        public LabelDirectory(IEnumerable<Label> all)
        {
            Reload(all);
        }

        /// <summary>
        /// Gets how many labels there are.
        /// </summary>
        public int Count => _byId.Count;

        /// <summary>
        /// Replaces the labels.
        /// </summary>
        /// <param name="all">The labels.</param>
        public void Reload(IEnumerable<Label> all)
        {
            _byId.Clear();
            _byName.Clear();
            foreach (var label in all)
            {
                Add(label);
            }
        }

        /// <summary>
        /// Adds a label.
        /// </summary>
        /// <param name="label">The label.</param>
        public void Add(Label label)
        {
            _byId[label.Id] = label;
            _byName[LabelPath.Normalize(label.Name)] = label;
        }

        /// <summary>
        /// Finds a label by identifier.
        /// </summary>
        /// <param name="id">The identifier.</param>
        /// <returns>The label, or <see langword="null"/>.</returns>
        public Label? ById(Guid id)
        {
            return _byId.GetValueOrDefault(id);
        }

        /// <summary>
        /// Finds a label by name.
        /// </summary>
        /// <param name="name">The name, in any spelling of its levels.</param>
        /// <returns>The label, or <see langword="null"/>.</returns>
        public Label? ByName(string name)
        {
            return _byName.GetValueOrDefault(LabelPath.Normalize(name));
        }
    }
}
