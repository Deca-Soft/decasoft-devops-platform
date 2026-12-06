using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Inventory;

public enum InventoryRemovalGuard
{
    GroupScan = 1,
    UnconfiguredGroups = 2,
}

public enum InventoryRemovalRefusalReason
{
    /// <summary>The removal looked like lost read access or a configuration mistake; an Admin may approve it.</summary>
    Implausible = 1,
    NoGroupConfigured = 2,
    TooManyGroups = 3,
}

public enum InventoryRemovalRefusalStatus
{
    Refused = 1,
    Approved = 2,
    Used = 3,
    Expired = 4,

    /// <summary>The guard let the next removal through on its own, or the group left the configuration.</summary>
    Cleared = 5,
}

/// <summary>
/// The latest refusal of one guard target (a resource group, or the unconfigured groups), and an Admin's approval of it.
/// The approval covers exactly the rows or groups refused, by <see cref="RemovalHash"/>; the job uses it once, in the
/// next run, or it expires.
/// </summary>
public sealed class InventoryRemovalRefusal
{
    public const string VersionConflictCode = "inventory.removal_refusal_version_conflict";

    public const string NotRefusedCode = "inventory.removal_refusal_not_refused";

    public const string NotApprovableCode = "inventory.removal_refusal_not_approvable";

    public const string ApprovedRemovalChangedCode = "inventory.approved_removal_changed";

    public const int RemovalHashLength = 32;

    /// <summary>Above this many rows a group's removal is not hashed, so it can't be approved: an Admin fixes the cause instead.</summary>
    public const int MaxApprovableRows = 50_000;

    public static readonly TimeSpan ApprovalLifetime = TimeSpan.FromHours(24);

    private InventoryRemovalRefusal()
    {
    }

    public int Id { get; private set; }

    public Guid CreationKey { get; private set; }

    public InventoryRemovalGuard Guard { get; private set; }

    public InventoryRemovalRefusalReason Reason { get; private set; }

    /// <summary>Null for <see cref="InventoryRemovalGuard.UnconfiguredGroups"/>.</summary>
    public Guid? SubscriptionId { get; private set; }

    /// <summary>Null for <see cref="InventoryRemovalGuard.UnconfiguredGroups"/>.</summary>
    public string? ResourceGroup { get; private set; }

    /// <summary><see cref="ResourceGroupNames.KeyOf"/> of <see cref="ResourceGroup"/>: the target is found by this.</summary>
    public string? ResourceGroupKey { get; private set; }

    /// <summary>The rows the guard counted when it refused: the group's, or the whole inventory's. For display only.</summary>
    public int Total { get; private set; }

    /// <summary>The rows the refused removal would have deleted.</summary>
    public int Removing { get; private set; }

    /// <summary>SHA-256 of what would be removed (<see cref="HashRows"/>, <see cref="HashGroups"/>); null when it can't be approved.</summary>
    public byte[]? RemovalHash { get; private set; }

    /// <summary>For the unconfigured groups: the groups and row counts the hash covers, as <see cref="DescribeGroups"/> writes them.</summary>
    public string? RemovedGroups { get; private set; }

    public InventoryRemovalRefusalStatus Status { get; private set; }

    public DateTimeOffset RefusedAtUtc { get; private set; }

    public int? RefusedInRunId { get; private set; }

    public int? ApprovedByUserId { get; private set; }

    /// <summary>Created by the page before the approval is sent, so a retried approval finds the one it already wrote.</summary>
    public Guid? ApprovalKey { get; private set; }

    public DateTimeOffset? ApprovedAtUtc { get; private set; }

    public DateTimeOffset? ApprovalExpiresAtUtc { get; private set; }

    /// <summary>The newest run when the approval was given (0 when none): only that run, or the first one after it, may use it.</summary>
    public int? LatestRunIdAtApproval { get; private set; }

    public DateTimeOffset? ClosedAtUtc { get; private set; }

    public int? UsedInRunId { get; private set; }

    public int Version { get; private set; }

    public bool IsApprovable => Reason == InventoryRemovalRefusalReason.Implausible && RemovalHash is not null;

    public static InventoryRemovalRefusal ForGroupScan(
        Guid creationKey, Guid subscriptionId, string resourceGroup, int total, int removing, byte[]? removalHash, int? inventoryRunId, DateTimeOffset refusedAtUtc)
    {
        if (subscriptionId == Guid.Empty || string.IsNullOrWhiteSpace(resourceGroup) || resourceGroup.Length > InventoryItem.ResourceGroupMaxLength)
        {
            throw new DomainException("inventory.scope_invalid", DomainErrorKind.Validation, "A refused removal of a resource group needs a subscription and a resource group.");
        }

        var refusal = Create(creationKey, InventoryRemovalGuard.GroupScan, subscriptionId, resourceGroup);
        refusal.SetRefused(InventoryRemovalRefusalReason.Implausible, total, removing, removalHash, removedGroups: null, inventoryRunId, refusedAtUtc);
        return refusal;
    }

    public static InventoryRemovalRefusal ForUnconfiguredGroups(
        Guid creationKey, InventoryRemovalRefusalReason reason, int total, int removing, byte[]? removalHash, string? removedGroups, int? inventoryRunId, DateTimeOffset refusedAtUtc)
    {
        var refusal = Create(creationKey, InventoryRemovalGuard.UnconfiguredGroups, subscriptionId: null, resourceGroup: null);
        refusal.SetRefused(reason, total, removing, removalHash, removedGroups, inventoryRunId, refusedAtUtc);
        return refusal;
    }

    private static InventoryRemovalRefusal Create(Guid creationKey, InventoryRemovalGuard guard, Guid? subscriptionId, string? resourceGroup)
    {
        if (creationKey == Guid.Empty)
        {
            throw new DomainException("inventory.removal_refusal_key_required", DomainErrorKind.Validation, "A refused removal needs a creation key.");
        }

        return new InventoryRemovalRefusal
        {
            CreationKey = creationKey,
            Guard = guard,
            SubscriptionId = subscriptionId,
            ResourceGroup = resourceGroup,
            ResourceGroupKey = resourceGroup is null ? null : ResourceGroupNames.KeyOf(resourceGroup),
        };
    }

    /// <summary>
    /// The guard refused again. The same removal still waiting for an Admin changes nothing, so an Admin looking at it can
    /// still approve; anything else is refused anew and any approval is dropped.
    /// </summary>
    public void Refuse(
        InventoryRemovalRefusalReason reason, int total, int removing, byte[]? removalHash, string? removedGroups, int? inventoryRunId, DateTimeOffset refusedAtUtc)
    {
        // Rewritten on every refusal, so a row whose key an earlier rule computed heals.
        ResourceGroupKey = ResourceGroup is null ? null : ResourceGroupNames.KeyOf(ResourceGroup);
        var sameRemoval = removalHash is not null
            ? RemovalHash is not null && removalHash.AsSpan().SequenceEqual(RemovalHash)
            : RemovalHash is null && Total == total && Removing == removing;
        if (Status == InventoryRemovalRefusalStatus.Refused && Reason == reason && sameRemoval)
        {
            return;
        }

        SetRefused(reason, total, removing, removalHash, removedGroups, inventoryRunId, refusedAtUtc);
        Version++;
    }

    private void SetRefused(
        InventoryRemovalRefusalReason reason, int total, int removing, byte[]? removalHash, string? removedGroups, int? inventoryRunId, DateTimeOffset refusedAtUtc)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(total);
        ArgumentOutOfRangeException.ThrowIfNegative(removing);
        if (removalHash is not null && removalHash.Length != RemovalHashLength)
        {
            throw new ArgumentException("A removal hash is a SHA-256.", nameof(removalHash));
        }

        Reason = reason;
        Total = total;
        Removing = removing;
        RemovalHash = removalHash;
        RemovedGroups = removedGroups;
        Status = InventoryRemovalRefusalStatus.Refused;
        RefusedAtUtc = refusedAtUtc.ToUniversalTime();
        RefusedInRunId = inventoryRunId;
        ApprovedByUserId = null;
        ApprovalKey = null;
        ApprovedAtUtc = null;
        ApprovalExpiresAtUtc = null;
        LatestRunIdAtApproval = null;
        ClosedAtUtc = null;
        UsedInRunId = null;
    }

    public void Approve(int expectedVersion, int approvedByUserId, Guid approvalKey, int latestRunId, DateTimeOffset approvedAtUtc)
    {
        if (expectedVersion != Version)
        {
            throw new DomainException(VersionConflictCode, DomainErrorKind.Conflict, "The refused removal changed after it was read.");
        }

        var at = approvedAtUtc.ToUniversalTime();
        var lapsed = Status == InventoryRemovalRefusalStatus.Approved && at >= ApprovalExpiresAtUtc;
        if (Status != InventoryRemovalRefusalStatus.Refused && !lapsed)
        {
            throw new DomainException(NotRefusedCode, DomainErrorKind.Conflict, "Only a refused removal can be approved.");
        }

        if (!IsApprovable)
        {
            throw new DomainException(NotApprovableCode, DomainErrorKind.Rule, "This refusal can't be approved: what would be removed isn't known exactly.");
        }

        if (approvalKey == Guid.Empty)
        {
            throw new DomainException("inventory.removal_approval_key_required", DomainErrorKind.Validation, "An approval needs a key.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(latestRunId);
        Status = InventoryRemovalRefusalStatus.Approved;
        ApprovedByUserId = approvedByUserId;
        ApprovalKey = approvalKey;
        ApprovedAtUtc = at;
        ApprovalExpiresAtUtc = at + ApprovalLifetime;
        LatestRunIdAtApproval = latestRunId;
        Version++;
    }

    /// <summary>
    /// Whether run <paramref name="inventoryRunId"/> may use the approval for this exact removal now.
    /// <paramref name="anotherRunSinceApproval"/>: whether a run other than this one started after the newest run at
    /// approval; run ids are IDENTITY values, which skip after a restart, so "next" can't be read from the ids alone.
    /// </summary>
    public bool CanUse(byte[] removalHash, int inventoryRunId, bool anotherRunSinceApproval, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(removalHash);
        return Status == InventoryRemovalRefusalStatus.Approved
            && RemovalHash is not null && removalHash.AsSpan().SequenceEqual(RemovalHash)
            && nowUtc < ApprovalExpiresAtUtc
            && LatestRunIdAtApproval is { } latest
            && (inventoryRunId == latest || (inventoryRunId > latest && !anotherRunSinceApproval));
    }

    public void Use(byte[] removalHash, int inventoryRunId, bool anotherRunSinceApproval, DateTimeOffset usedAtUtc)
    {
        if (!CanUse(removalHash, inventoryRunId, anotherRunSinceApproval, usedAtUtc))
        {
            throw new DomainException("inventory.removal_not_approved", DomainErrorKind.Rule, "No valid approval covers this removal.");
        }

        Status = InventoryRemovalRefusalStatus.Used;
        UsedInRunId = inventoryRunId;
        ClosedAtUtc = usedAtUtc.ToUniversalTime();
        Version++;
    }

    /// <summary>Nothing is left to approve: a waiting refusal is cleared, an unused approval expires.</summary>
    public void Close(DateTimeOffset closedAtUtc)
    {
        if (Status == InventoryRemovalRefusalStatus.Approved)
        {
            Expire(closedAtUtc);
        }
        else if (Status == InventoryRemovalRefusalStatus.Refused)
        {
            Status = InventoryRemovalRefusalStatus.Cleared;
            ClosedAtUtc = closedAtUtc.ToUniversalTime();
            Version++;
        }
    }

    /// <summary>An approval the next run did not use is gone; nothing else changes.</summary>
    public void Expire(DateTimeOffset expiredAtUtc)
    {
        if (Status != InventoryRemovalRefusalStatus.Approved)
        {
            return;
        }

        Status = InventoryRemovalRefusalStatus.Expired;
        ClosedAtUtc = expiredAtUtc.ToUniversalTime();
        Version++;
    }

    /// <summary>The rows a scan would delete, by their resource ID hashes, in any order.</summary>
    public static byte[] HashRows(IEnumerable<byte[]> resourceIdHashes)
    {
        ArgumentNullException.ThrowIfNull(resourceIdHashes);
        var sorted = resourceIdHashes.ToList();
        sorted.Sort((a, b) => a.AsSpan().SequenceCompareTo(b));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var row in sorted)
        {
            hash.AppendData(row);
        }

        return hash.GetHashAndReset();
    }

    /// <summary>The groups the unconfigured removal would delete with their row counts, in any order; names compared by <see cref="ResourceGroupNames"/> (ASCII case only).</summary>
    public static byte[] HashGroups(IEnumerable<InventoryGroupCount> groups) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(Normalized(groups, g => ResourceGroupNames.KeyOf(g.ResourceGroup))));

    public static string DescribeGroups(IEnumerable<InventoryGroupCount> groups) => Normalized(groups, g => g.ResourceGroup);

    private static string Normalized(IEnumerable<InventoryGroupCount> groups, Func<InventoryGroupCount, string> name)
    {
        ArgumentNullException.ThrowIfNull(groups);
        return string.Join('\n', groups
            .Select(g => string.Create(CultureInfo.InvariantCulture, $"{g.SubscriptionId:D}/{name(g)}:{g.Rows}"))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ThenBy(line => line, StringComparer.Ordinal));
    }
}
