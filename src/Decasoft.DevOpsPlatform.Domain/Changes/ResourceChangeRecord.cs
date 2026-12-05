using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Changes;

/// <summary>
/// A change Azure reported for a watched resource group (Event Grid → Storage queue, docs/16 V4).
/// Insert-only fact written by the change feed job, not by a person, so it has no user audit columns.
/// (<see cref="EventSource"/>, <see cref="EventId"/>) is unique: Event Grid delivers at least once, and the
/// unique index is what makes a repeated delivery a no-op (docs/17, "Idempotency everywhere").
/// Only the caller's object ID is kept, never the token claims (names, e-mail).
/// </summary>
public sealed class ResourceChangeRecord
{
    public const int EventSourceMaxLength = 300;
    public const int EventIdMaxLength = 64;
    public const int EventTypeMaxLength = 128;
    public const int OperationNameMaxLength = 256;
    public const int ResourceUriMaxLength = 2048;
    public const int StatusMaxLength = 64;
    public const int PrincipalTypeMaxLength = 64;

    private ResourceChangeRecord()
    {
    }

    public int Id { get; private set; }

    /// <summary>The Event Grid topic (the watched resource group).</summary>
    public string EventSource { get; private set; } = string.Empty;

    public string EventId { get; private set; } = string.Empty;

    public string EventType { get; private set; } = string.Empty;

    public string OperationName { get; private set; } = string.Empty;

    public string ResourceUri { get; private set; } = string.Empty;

    public string Status { get; private set; } = string.Empty;

    public DateTimeOffset OccurredAtUtc { get; private set; }

    public DateTimeOffset ReceivedAtUtc { get; private set; }

    public Guid? CallerPrincipalId { get; private set; }

    public string? CallerPrincipalType { get; private set; }

#pragma warning disable CA1054 // ResourceUri is an Azure resource ID, not a web address.
    public static ResourceChangeRecord Create(
        string eventSource,
        string eventId,
        string eventType,
        string operationName,
        string resourceUri,
        string status,
        DateTimeOffset occurredAtUtc,
        DateTimeOffset receivedAtUtc,
        Guid? callerPrincipalId,
        string? callerPrincipalType)
#pragma warning restore CA1054
    {
        return new ResourceChangeRecord
        {
            EventSource = Required(eventSource, EventSourceMaxLength, nameof(eventSource)),
            EventId = Required(eventId, EventIdMaxLength, nameof(eventId)),
            EventType = Required(eventType, EventTypeMaxLength, nameof(eventType)),
            OperationName = Required(operationName, OperationNameMaxLength, nameof(operationName)),
            ResourceUri = Required(resourceUri, ResourceUriMaxLength, nameof(resourceUri)),
            Status = Required(status, StatusMaxLength, nameof(status)),
            OccurredAtUtc = occurredAtUtc.ToUniversalTime(),
            ReceivedAtUtc = receivedAtUtc.ToUniversalTime(),
            CallerPrincipalId = callerPrincipalId,
            CallerPrincipalType = callerPrincipalType is null ? null : Truncate(callerPrincipalType, PrincipalTypeMaxLength),
        };
    }

    private static string Required(string value, int maxLength, string field)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maxLength)
        {
            throw new DomainException("change.field_invalid", DomainErrorKind.Validation, $"The change event field '{field}' is missing or too long.");
        }

        return value;
    }

    private static string Truncate(string value, int maxLength) => value.Length <= maxLength ? value : value[..maxLength];
}
