namespace Decasoft.DevOpsPlatform.Application.Azure.Changes;

/// <summary>
/// The queue Event Grid writes resource changes to. Delivery is at least once: a message is only removed
/// after the change is recorded, so a crash in between means it comes back and is skipped as a duplicate.
/// </summary>
public interface IChangeFeed
{
    Task<IReadOnlyList<ChangeFeedMessage>> ReceiveAsync(int maxMessages, CancellationToken cancellationToken);

    /// <summary>Removes the message after its change was recorded (or found already recorded).</summary>
    Task CompleteAsync(ChangeFeedMessage message, CancellationToken cancellationToken);

    /// <summary>Moves a message that can't be read to the poison queue, so it is kept for a person to look at.</summary>
    Task MoveToPoisonAsync(ChangeFeedMessage message, CancellationToken cancellationToken);
}

/// <param name="Change">Null when the body isn't a resource event the platform understands.</param>
/// <param name="Body">The raw message, only to move it to the poison queue. Holds token claims: never log it.</param>
public sealed record ChangeFeedMessage(
    string MessageId,
    string PopReceipt,
    long DequeueCount,
    ResourceChange? Change,
    ReadOnlyMemory<byte> Body);

/// <summary>A resource change as Event Grid reported it, reduced to what the platform keeps.</summary>
/// <param name="CallerPrincipalId">The role assignment's principal (<c>authorization.evidence</c>): a group when access came through one.</param>
/// <param name="CallerObjectId">The token's <c>oid</c> claim, the identity that made the call; not stored.</param>
public sealed record ResourceChange(
    string EventSource,
    string EventId,
    string EventType,
    string OperationName,
    string ResourceUri,
    string Status,
    DateTimeOffset OccurredAt,
    Guid? CallerPrincipalId,
    string? CallerPrincipalType,
    Guid? CallerObjectId);
