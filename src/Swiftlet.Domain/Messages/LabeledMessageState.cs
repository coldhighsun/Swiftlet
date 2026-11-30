namespace Swiftlet.Domain.Messages;

/// <summary>
/// One link between a label and a cached message, with the message's read state; used to count messages per label
/// without loading them.
/// </summary>
/// <param name="LabelId">The label.</param>
/// <param name="MessageId">The message; unique across accounts.</param>
/// <param name="IsRead">Whether the message has been read.</param>
public sealed record LabeledMessageState(Guid LabelId, Guid MessageId, bool IsRead);
