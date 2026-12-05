using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Inventory;

public enum InventoryScanStatus
{
    Running = 1,
    Completed = 2,
    Failed = 3,
}

/// <summary>
/// One run of the inventory sync over one resource group. Rows that Azure no longer reports are deleted
/// only when a run completes; a run that failed halfway deletes nothing (docs/17, Azure Resource Graph).
/// Written by the sync job, not by a person.
/// </summary>
public sealed class InventoryScan
{
    public const int ResourceGroupMaxLength = InventoryItem.ResourceGroupMaxLength;

    private InventoryScan()
    {
    }

    public int Id { get; private set; }

    public Guid SubscriptionId { get; private set; }

    public string ResourceGroup { get; private set; } = string.Empty;

    public InventoryScanStatus Status { get; private set; }

    public DateTimeOffset StartedAtUtc { get; private set; }

    public DateTimeOffset? FinishedAtUtc { get; private set; }

    public int ItemsSeen { get; private set; }

    public int ItemsRemoved { get; private set; }

    public static InventoryScan Start(Guid subscriptionId, string resourceGroup, DateTimeOffset startedAtUtc)
    {
        if (subscriptionId == Guid.Empty || string.IsNullOrWhiteSpace(resourceGroup) || resourceGroup.Length > ResourceGroupMaxLength)
        {
            throw new DomainException("inventory.scope_invalid", DomainErrorKind.Validation, "An inventory scan needs a subscription and a resource group.");
        }

        return new InventoryScan
        {
            SubscriptionId = subscriptionId,
            ResourceGroup = resourceGroup,
            Status = InventoryScanStatus.Running,
            StartedAtUtc = startedAtUtc.ToUniversalTime(),
        };
    }

    /// <summary>
    /// A scan may delete at most this share of a resource group's rows. Resource Graph silently leaves out
    /// resources the identity can't read (learn.microsoft.com/azure/governance/resource-graph/overview#permissions-in-azure-resource-graph),
    /// so a lost role assignment looks like "everything was deleted". Above this share the scan fails instead.
    /// </summary>
    public const double MaxRemovedShare = 0.5;

    /// <summary>Below this many rows a group is small enough that removing most of them is believable.</summary>
    public const int MinRowsForShareCheck = 10;

    /// <summary>Throws when deleting <paramref name="notSeen"/> of <paramref name="total"/> rows looks like a read problem, not real deletions.</summary>
    public static void EnsurePlausibleRemoval(int itemsSeen, int total, int notSeen)
    {
        var emptyButHadRows = itemsSeen == 0 && total > 0;
        var tooMany = total >= MinRowsForShareCheck && notSeen > total * MaxRemovedShare;
        if (emptyButHadRows || tooMany)
        {
            throw new DomainException(
                "inventory.removal_implausible",
                DomainErrorKind.Rule,
                $"The scan would delete {notSeen} of {total} rows; that looks like missing read access, so nothing was deleted.");
        }
    }

    public void Complete(int itemsSeen, int itemsRemoved, DateTimeOffset finishedAtUtc)
    {
        EnsureRunning();
        ItemsSeen = Math.Max(itemsSeen, 0);
        ItemsRemoved = Math.Max(itemsRemoved, 0);
        Status = InventoryScanStatus.Completed;
        FinishedAtUtc = finishedAtUtc.ToUniversalTime();
    }

    public void Fail(int itemsSeen, DateTimeOffset finishedAtUtc)
    {
        EnsureRunning();
        ItemsSeen = Math.Max(itemsSeen, 0);
        Status = InventoryScanStatus.Failed;
        FinishedAtUtc = finishedAtUtc.ToUniversalTime();
    }

    private void EnsureRunning()
    {
        if (Status != InventoryScanStatus.Running)
        {
            throw new DomainException("inventory.scan_finished", DomainErrorKind.Conflict, "This inventory scan has already finished.");
        }
    }
}
