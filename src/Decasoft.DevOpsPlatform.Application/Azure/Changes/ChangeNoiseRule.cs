namespace Decasoft.DevOpsPlatform.Application.Azure.Changes;

/// <summary>
/// The change events that are never stored (docs/16, V4): the account SAS that Event Grid's own delivery identity
/// lists to write each event to the queue. With no delivery principal configured nothing is discarded.
/// </summary>
public sealed class ChangeNoiseRule
{
    public const string ListAccountSasOperation = "Microsoft.Storage/storageAccounts/listAccountSas/action";

    public ChangeNoiseRule(Guid? deliveryPrincipalId)
    {
        if (deliveryPrincipalId == Guid.Empty)
        {
            throw new ArgumentException("The delivery principal must be a real object ID.", nameof(deliveryPrincipalId));
        }

        DeliveryPrincipalId = deliveryPrincipalId;
    }

    public Guid? DeliveryPrincipalId { get; }

    public bool IsNoise(ResourceChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        // Azure's casing of operation names varies; an exact compare would let the noise through.
        return DeliveryPrincipalId is { } deliveryPrincipal
            && change.CallerPrincipalId == deliveryPrincipal
            && string.Equals(change.OperationName, ListAccountSasOperation, StringComparison.OrdinalIgnoreCase);
    }
}
