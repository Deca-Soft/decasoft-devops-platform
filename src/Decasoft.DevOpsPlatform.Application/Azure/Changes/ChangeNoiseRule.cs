namespace Decasoft.DevOpsPlatform.Application.Azure.Changes;

/// <summary>
/// The change events that are never stored (docs/16, V4): the account SAS that Event Grid's own delivery identity
/// lists on the queue's storage account to write each event. With no delivery principal configured nothing is discarded.
/// </summary>
public sealed class ChangeNoiseRule
{
    public const string ListAccountSasOperation = "Microsoft.Storage/storageAccounts/listAccountSas/action";

    public ChangeNoiseRule(Guid? deliveryPrincipalId, string? queueStorageAccount)
    {
        if (deliveryPrincipalId == Guid.Empty)
        {
            throw new ArgumentException("The delivery principal must be a real object ID.", nameof(deliveryPrincipalId));
        }

        if (deliveryPrincipalId is not null && string.IsNullOrWhiteSpace(queueStorageAccount))
        {
            throw new ArgumentException("A delivery principal needs the queue's storage account.", nameof(queueStorageAccount));
        }

        DeliveryPrincipalId = deliveryPrincipalId;
        QueueStorageAccount = deliveryPrincipalId is null ? null : queueStorageAccount;
    }

    public static ChangeNoiseRule None { get; } = new(deliveryPrincipalId: null, queueStorageAccount: null);

    public Guid? DeliveryPrincipalId { get; }

    public string? QueueStorageAccount { get; }

    /// <summary>
    /// True only when every part holds; anything missing or different keeps the event as signal, because a
    /// <c>listAccountSas</c> by anyone else mints a credential for the account.
    /// </summary>
    public bool IsNoise(ResourceChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        // Azure's casing of names and IDs varies; an exact compare would let the noise through.
        return DeliveryPrincipalId is { } deliveryPrincipal
            && change.CallerPrincipalId == deliveryPrincipal
            && string.Equals(change.CallerPrincipalType, "ServicePrincipal", StringComparison.OrdinalIgnoreCase)
            && (change.CallerObjectId is null || change.CallerObjectId == deliveryPrincipal)
            && string.Equals(change.EventType, "Microsoft.Resources.ResourceActionSuccess", StringComparison.OrdinalIgnoreCase)
            && string.Equals(change.Status, "Succeeded", StringComparison.OrdinalIgnoreCase)
            && string.Equals(change.OperationName, ListAccountSasOperation, StringComparison.OrdinalIgnoreCase)
            && IsQueueAccount(change.ResourceUri);
    }

    // The event names the subscription and group, the queue URI does not: provider and account name are what both carry.
    private bool IsQueueAccount(string resourceUri) =>
        resourceUri.EndsWith($"/providers/Microsoft.Storage/storageAccounts/{QueueStorageAccount}", StringComparison.OrdinalIgnoreCase);
}
