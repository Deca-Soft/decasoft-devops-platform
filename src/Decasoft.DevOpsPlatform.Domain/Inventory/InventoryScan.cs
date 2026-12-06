using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Inventory;

public enum InventoryScanStatus
{
    Running = 1,
    Completed = 2,
    Failed = 3,
}

public enum InventoryScanKind
{
    Scan = 1,

    /// <summary>Not a read of Azure: records that a group left the configuration and its rows were deleted.</summary>
    Removal = 2,
}

/// <summary>Written only by the sync job, so it has no user audit columns.</summary>
public sealed class InventoryScan
{
    public const int ResourceGroupMaxLength = InventoryItem.ResourceGroupMaxLength;

    public const int FailureCodeMaxLength = 64;

    public const int LatestPerGroupMaxCount = 100;

    public const string RemovalImplausibleCode = "inventory.removal_implausible";

    public const string ScanErrorCode = "inventory.scan_error";

    public const string ScanIdNotNewerCode = "inventory.scan_id_not_newer";

    public const string UnconfiguredRemovalRefusedCode = "inventory.unconfigured_removal_refused";

    private InventoryScan()
    {
    }

    public int Id { get; private set; }

    public Guid SubscriptionId { get; private set; }

    public string ResourceGroup { get; private set; } = string.Empty;

    /// <summary><see cref="ResourceGroupNames.KeyOf"/> of <see cref="ResourceGroup"/>: every match by group compares this.</summary>
    public string ResourceGroupKey { get; private set; } = string.Empty;

    public InventoryScanKind Kind { get; private set; }

    public InventoryScanStatus Status { get; private set; }

    public DateTimeOffset StartedAtUtc { get; private set; }

    public DateTimeOffset? FinishedAtUtc { get; private set; }

    public int ItemsSeen { get; private set; }

    public int ItemsRemoved { get; private set; }

    public string? FailureCode { get; private set; }

    /// <summary>Null for records written before runs were recorded, or outside a run.</summary>
    public int? InventoryRunId { get; private set; }

    public static InventoryScan Start(Guid subscriptionId, string resourceGroup, DateTimeOffset startedAtUtc, int inventoryRunId) =>
        Create(subscriptionId, resourceGroup, startedAtUtc, inventoryRunId);

    /// <summary>Outside a run, as records were written before runs existed: for tests only.</summary>
    internal static InventoryScan Start(Guid subscriptionId, string resourceGroup, DateTimeOffset startedAtUtc) =>
        Create(subscriptionId, resourceGroup, startedAtUtc, inventoryRunId: null);

    /// <summary>Completed at once, so it supersedes the group's last failed or running scan.</summary>
    public static InventoryScan RecordRemoval(Guid subscriptionId, string resourceGroup, int itemsRemoved, DateTimeOffset removedAtUtc, int inventoryRunId) =>
        Removal(Create(subscriptionId, resourceGroup, removedAtUtc, inventoryRunId), itemsRemoved, removedAtUtc);

    /// <summary>Outside a run, as records were written before runs existed: for tests only.</summary>
    internal static InventoryScan RecordRemoval(Guid subscriptionId, string resourceGroup, int itemsRemoved, DateTimeOffset removedAtUtc) =>
        Removal(Create(subscriptionId, resourceGroup, removedAtUtc, inventoryRunId: null), itemsRemoved, removedAtUtc);

    private static InventoryScan Removal(InventoryScan record, int itemsRemoved, DateTimeOffset removedAtUtc)
    {
        record.Kind = InventoryScanKind.Removal;
        record.Complete(0, itemsRemoved, removedAtUtc);
        return record;
    }

    private static InventoryScan Create(Guid subscriptionId, string resourceGroup, DateTimeOffset startedAtUtc, int? inventoryRunId)
    {
        if (subscriptionId == Guid.Empty || string.IsNullOrWhiteSpace(resourceGroup) || resourceGroup.Length > ResourceGroupMaxLength)
        {
            throw new DomainException("inventory.scope_invalid", DomainErrorKind.Validation, "An inventory scan needs a subscription and a resource group.");
        }

        return new InventoryScan
        {
            SubscriptionId = subscriptionId,
            ResourceGroup = resourceGroup,
            ResourceGroupKey = ResourceGroupNames.KeyOf(resourceGroup),
            Kind = InventoryScanKind.Scan,
            Status = InventoryScanStatus.Running,
            StartedAtUtc = startedAtUtc.ToUniversalTime(),
            InventoryRunId = inventoryRunId,
        };
    }

    /// <summary>
    /// Resource Graph silently leaves out resources the identity can't read (learn.microsoft.com/azure/governance/resource-graph/overview#permissions-in-azure-resource-graph),
    /// so a lost role assignment looks like mass deletion: above this share the scan fails instead.
    /// </summary>
    public const double MaxRemovedShare = 0.5;

    /// <summary>Below this many rows, removing most of a group is believable.</summary>
    public const int MinRowsForShareCheck = 10;

    public static bool IsPlausibleRemoval(int itemsSeen, int total, int notSeen)
    {
        var emptyButHadRows = itemsSeen == 0 && total > 0;
        var tooMany = total >= MinRowsForShareCheck && notSeen > total * MaxRemovedShare;
        return !emptyButHadRows && !tooMany;
    }

    public static DomainException RemovalImplausible(int total, int notSeen) =>
        new(RemovalImplausibleCode, DomainErrorKind.Rule, $"The scan would delete {notSeen} of {total} rows; that looks like missing read access, so nothing was deleted.");

    /// <summary>
    /// The same thresholds over the whole inventory, for groups taken out of the configuration: a configuration that
    /// keeps no rows (every group mistyped) or drops most of a large inventory is more likely a mistake than a decision.
    /// </summary>
    public static bool IsPlausibleUnconfiguredRemoval(int total, int removing)
    {
        var keepsNothing = removing > 0 && removing >= total;
        var tooMany = total >= MinRowsForShareCheck && removing > total * MaxRemovedShare;
        return !keepsNothing && !tooMany;
    }

    public static DomainException UnconfiguredRemovalRefused(int total, int removing) =>
        new(UnconfiguredRemovalRefusedCode, DomainErrorKind.Rule, $"Removing the resource groups no longer configured would delete {removing} of {total} rows; that looks like a configuration mistake, so nothing was deleted.");

    public void Complete(int itemsSeen, int itemsRemoved, DateTimeOffset finishedAtUtc)
    {
        EnsureRunning();
        ResourceGroupKey = ResourceGroupNames.KeyOf(ResourceGroup);
        ItemsSeen = Math.Max(itemsSeen, 0);
        ItemsRemoved = Math.Max(itemsRemoved, 0);
        Status = InventoryScanStatus.Completed;
        FinishedAtUtc = finishedAtUtc.ToUniversalTime();
    }

    public void Fail(int itemsSeen, string failureCode, DateTimeOffset finishedAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failureCode);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(failureCode.Length, FailureCodeMaxLength, nameof(failureCode));
        EnsureRunning();
        ResourceGroupKey = ResourceGroupNames.KeyOf(ResourceGroup);
        ItemsSeen = Math.Max(itemsSeen, 0);
        FailureCode = failureCode;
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
