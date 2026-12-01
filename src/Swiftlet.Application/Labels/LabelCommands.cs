using Mediator;
using Swiftlet.Application.Logging;
using Swiftlet.Domain.Labels;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Application.Labels;

/// <summary>
/// Creates a label.
/// </summary>
/// <param name="Name">The label name.</param>
/// <param name="Color">The color as <c>#RRGGBB</c>.</param>
public sealed record CreateLabelCommand(string Name, string Color) : ICommand<Guid>, ILogDetails
{
    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        return $"label {Name}";
    }
}

/// <summary>
/// Handles <see cref="CreateLabelCommand"/>.
/// </summary>
/// <param name="labels">The label repository.</param>
public sealed class CreateLabelCommandHandler(ILabelRepository labels) : ICommandHandler<CreateLabelCommand, Guid>
{
    /// <inheritdoc />
    public async ValueTask<Guid> Handle(CreateLabelCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var label = Label.Create(command.Name, command.Color);
        if (await labels.NameExistsAsync(label.Name, null, cancellationToken))
        {
            throw new InvalidOperationException($"A label named '{label.Name}' already exists.");
        }

        await labels.AddAsync(label, cancellationToken);
        return label.Id;
    }
}

/// <summary>
/// Renames and recolors a label.
/// </summary>
/// <param name="LabelId">The label identifier.</param>
/// <param name="Name">The new name.</param>
/// <param name="Color">The new color as <c>#RRGGBB</c>.</param>
public sealed record UpdateLabelCommand(Guid LabelId, string Name, string Color) : ICommand<Unit>, ILogDetails
{
    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return $"label {names.Label(LabelId)}, name {Name}";
    }
}

/// <summary>
/// Handles <see cref="UpdateLabelCommand"/>.
/// </summary>
/// <param name="labels">The label repository.</param>
public sealed class UpdateLabelCommandHandler(ILabelRepository labels) : ICommandHandler<UpdateLabelCommand, Unit>
{
    /// <inheritdoc />
    public async ValueTask<Unit> Handle(UpdateLabelCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var label = await labels.GetAsync(command.LabelId, cancellationToken)
            ?? throw new InvalidOperationException($"Label {command.LabelId} was not found.");
        if (await labels.NameExistsAsync(command.Name, label.Id, cancellationToken))
        {
            throw new InvalidOperationException($"A label named '{command.Name.Trim()}' already exists.");
        }

        label.Rename(command.Name);
        label.SetColor(command.Color);
        await labels.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

/// <summary>
/// Deletes a label. Messages that carried it are kept.
/// </summary>
/// <param name="LabelId">The label identifier.</param>
public sealed record DeleteLabelCommand(Guid LabelId) : ICommand<Unit>, ILogDetails
{
    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return $"label {names.Label(LabelId)}";
    }
}

/// <summary>
/// Handles <see cref="DeleteLabelCommand"/>.
/// </summary>
/// <param name="labels">The label repository.</param>
public sealed class DeleteLabelCommandHandler(ILabelRepository labels) : ICommandHandler<DeleteLabelCommand, Unit>
{
    /// <inheritdoc />
    public async ValueTask<Unit> Handle(DeleteLabelCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await labels.DeleteAsync(command.LabelId, cancellationToken);
        return Unit.Value;
    }
}

/// <summary>
/// Renames a group of the label tree: every label named <c>OldPath</c> or below it gets <c>NewPath</c> as its new prefix.
/// All or none are renamed.
/// </summary>
/// <param name="OldPath">The group path, such as <c>Work</c>.</param>
/// <param name="NewPath">The new group path.</param>
public sealed record RenameLabelGroupCommand(string OldPath, string NewPath) : ICommand<int>, ILogDetails
{
    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        return $"group {OldPath} to {NewPath}";
    }
}

/// <summary>
/// Handles <see cref="RenameLabelGroupCommand"/>.
/// </summary>
/// <param name="labels">The label repository.</param>
public sealed class RenameLabelGroupCommandHandler(ILabelRepository labels) : ICommandHandler<RenameLabelGroupCommand, int>
{
    /// <inheritdoc />
    public async ValueTask<int> Handle(RenameLabelGroupCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var oldPath = LabelPath.Normalize(command.OldPath);
        var newPath = LabelPath.Normalize(command.NewPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(oldPath, nameof(command));
        ArgumentException.ThrowIfNullOrWhiteSpace(newPath, nameof(command));

        var all = await labels.GetAllAsync(cancellationToken);
        var affected = all.Where(l => LabelPath.IsUnder(LabelPath.Normalize(l.Name), oldPath)).ToList();
        if (affected.Count == 0)
        {
            throw new InvalidOperationException($"No label is named or below '{oldPath}'.");
        }

        // Every new name is checked before the first one is applied, so a refusal leaves all labels as they were.
        var renamed = affected
            .Select(l => (Label: l, Name: newPath + LabelPath.Normalize(l.Name)[oldPath.Length..]))
            .ToList();
        if (renamed.Any(r => r.Name.Length > Label.MaxNameLength))
        {
            throw new ArgumentException($"Label name must be at most {Label.MaxNameLength} characters.", nameof(command));
        }

        var taken = new HashSet<string>(
            all.Except(affected).Select(l => l.Name.Trim()),
            StringComparer.OrdinalIgnoreCase);
        if (renamed.Any(r => !taken.Add(r.Name)))
        {
            throw new InvalidOperationException($"A label named '{newPath}' or below already exists.");
        }

        foreach (var (label, name) in renamed)
        {
            label.Rename(name);
        }

        await labels.SaveChangesAsync(cancellationToken);
        return renamed.Count;
    }
}

/// <summary>
/// Deletes a label and every label below it in the tree. Messages that carried them are kept.
/// </summary>
/// <param name="Path">The label or group path, such as <c>Work</c>.</param>
public sealed record DeleteLabelGroupCommand(string Path) : ICommand<int>, ILogDetails
{
    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        return $"group {Path}";
    }
}

/// <summary>
/// Handles <see cref="DeleteLabelGroupCommand"/>.
/// </summary>
/// <param name="labels">The label repository.</param>
public sealed class DeleteLabelGroupCommandHandler(ILabelRepository labels) : ICommandHandler<DeleteLabelGroupCommand, int>
{
    /// <inheritdoc />
    public async ValueTask<int> Handle(DeleteLabelGroupCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var path = LabelPath.Normalize(command.Path);
        ArgumentException.ThrowIfNullOrWhiteSpace(path, nameof(command));

        var doomed = (await labels.GetAllAsync(cancellationToken))
            .Where(l => LabelPath.IsUnder(LabelPath.Normalize(l.Name), path))
            .ToList();
        foreach (var label in doomed)
        {
            await labels.DeleteAsync(label.Id, cancellationToken);
        }

        return doomed.Count;
    }
}

/// <summary>
/// Attaches a label to a message or removes it. The state is local.
/// </summary>
/// <param name="AccountId">The account that owns the message.</param>
/// <param name="MessageId">The message identifier.</param>
/// <param name="LabelId">The label identifier.</param>
/// <param name="Assigned">Whether the label should be attached.</param>
public sealed record SetMessageLabelCommand(Guid AccountId, Guid MessageId, Guid LabelId, bool Assigned) : ICommand<Unit>, IAccountRequest, ILogDetails
{
    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return $"message {MessageId}, label {names.Label(LabelId)}, assigned {Assigned}";
    }
}

/// <summary>
/// Handles <see cref="SetMessageLabelCommand"/>.
/// </summary>
/// <param name="messages">The message repository.</param>
/// <param name="labels">The label repository.</param>
public sealed class SetMessageLabelCommandHandler(IMessageRepository messages, ILabelRepository labels)
    : ICommandHandler<SetMessageLabelCommand, Unit>
{
    /// <inheritdoc />
    public async ValueTask<Unit> Handle(SetMessageLabelCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var message = await messages.GetAsync(command.AccountId, command.MessageId, cancellationToken)
            ?? throw new InvalidOperationException($"Message {command.MessageId} was not found.");
        if (command.Assigned)
        {
            var label = await labels.GetAsync(command.LabelId, cancellationToken)
                ?? throw new InvalidOperationException($"Label {command.LabelId} was not found.");
            message.AddLabel(label);
        }
        else
        {
            message.RemoveLabel(command.LabelId);
        }

        await messages.SaveLabelsAsync(message, cancellationToken);
        return Unit.Value;
    }
}

/// <summary>
/// Stores the order of the labels in the tree.
/// </summary>
/// <param name="LabelIds">The label identifiers in the wanted order.</param>
public sealed record ReorderLabelsCommand(IReadOnlyList<Guid> LabelIds) : ICommand<Unit>, ILogDetails
{
    /// <inheritdoc />
    public string DescribeForLog(LogNames names)
    {
        return $"count={LabelIds.Count}";
    }
}

/// <summary>
/// Handles <see cref="ReorderLabelsCommand"/>.
/// </summary>
/// <param name="labels">The label repository.</param>
public sealed class ReorderLabelsCommandHandler(ILabelRepository labels) : ICommandHandler<ReorderLabelsCommand, Unit>
{
    /// <inheritdoc />
    public async ValueTask<Unit> Handle(ReorderLabelsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        await labels.ReorderAsync(command.LabelIds, cancellationToken);
        return Unit.Value;
    }
}
