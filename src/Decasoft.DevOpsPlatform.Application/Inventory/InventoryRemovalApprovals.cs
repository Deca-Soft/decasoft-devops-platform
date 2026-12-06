using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <param name="ResourceGroup">Null, as <see cref="SubscriptionId"/>, for the unconfigured groups; otherwise from Azure: untrusted text.</param>
/// <param name="RemovedGroups">For the unconfigured groups, one "subscription/group:rows" line per group; group names come from Azure.</param>
public sealed record InventoryRemovalRefusalDto(
    int InventoryRemovalRefusalId,
    int Version,
    InventoryRemovalGuard Guard,
    InventoryRemovalRefusalReason Reason,
    Guid? SubscriptionId,
    string? ResourceGroup,
    int Total,
    int Removing,
    string? RemovedGroups,
    bool IsApprovable,
    InventoryRemovalRefusalStatus Status,
    DateTimeOffset RefusedAtUtc,
    DateTimeOffset? ApprovedAtUtc,
    DateTimeOffset? ApprovalExpiresAtUtc);

/// <param name="CanApprove">Whether the current user may approve; the approval is checked again when made.</param>
/// <param name="MoreThanListed">Only the first <see cref="InventoryScan.LatestPerGroupMaxCount"/> are listed.</param>
/// <param name="AsOfUtc">When the list was read, to judge an approval's expiry by the server's clock.</param>
public sealed record InventoryRemovalRefusalsDto(IReadOnlyList<InventoryRemovalRefusalDto> Refusals, bool CanApprove, bool MoreThanListed, DateTimeOffset AsOfUtc);

public sealed class InventoryRemovalApprovals(
    IInventoryRemovalRefusalRepository refusals,
    IInventoryRunRepository runs,
    IAuditEntryRepository audit,
    IUnitOfWork unitOfWork,
    IAuthorizer authorizer,
    IActionGuard guard,
    ICurrentUser user,
    TimeProvider time)
{
    public async Task<InventoryRemovalRefusalsDto> ListOpenAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadInventory);
        // Shown only to who may approve them (Sebs, DOP-76): a refusal names groups the user may not see.
        if (!authorizer.IsAllowed(AppAction.ApproveInventoryRemoval))
        {
            return new InventoryRemovalRefusalsDto([], CanApprove: false, MoreThanListed: false, time.GetUtcNow());
        }

        var open = await refusals.ListOpenAsync(InventoryRemovalProjections.Refusal, cancellationToken).ConfigureAwait(false);
        return new InventoryRemovalRefusalsDto(
            [.. open.Take(InventoryScan.LatestPerGroupMaxCount)],
            CanApprove: true,
            MoreThanListed: open.Count > InventoryScan.LatestPerGroupMaxCount,
            time.GetUtcNow());
    }

    /// <param name="approvalKey">Created by the page once per click, so a retried approval is recognised as the same one.</param>
    public async Task ApproveAsync(int inventoryRemovalRefusalId, int expectedVersion, Guid approvalKey, CancellationToken cancellationToken)
    {
        await guard.DemandAsync(AppAction.ApproveInventoryRemoval, cancellationToken).ConfigureAwait(false);
        var approvedBy = user.UserId;

        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                var refusal = await refusals.GetForUpdateAsync(inventoryRemovalRefusalId, ct).ConfigureAwait(false)
                    ?? throw new DomainException("inventory.removal_refusal_not_found", DomainErrorKind.NotFound, "The refused removal doesn't exist.");
                if (refusal.ApprovalKey == approvalKey)
                {
                    // A retry after a commit whose answer was lost: the first attempt already approved and audited it.
                    return;
                }

                var latestRunId = await runs.GetLatestIdAsync(ct).ConfigureAwait(false);
                var now = time.GetUtcNow();
                refusal.Approve(expectedVersion, approvedBy, approvalKey, latestRunId, now);
                audit.Add(AuditEntry.RemovalApproved(approvalKey, refusal, now));
            },
            cancellationToken).ConfigureAwait(false);
    }
}

// No method calls: the repository translates it to SQL.
internal static class InventoryRemovalProjections
{
    public static readonly Expression<Func<InventoryRemovalRefusal, InventoryRemovalRefusalDto>> Refusal = r =>
        new InventoryRemovalRefusalDto(
            r.Id, r.Version, r.Guard, r.Reason, r.SubscriptionId, r.ResourceGroup, r.Total, r.Removing, r.RemovedGroups,
            r.Reason == InventoryRemovalRefusalReason.Implausible && r.RemovalHash != null, r.Status, r.RefusedAtUtc, r.ApprovedAtUtc, r.ApprovalExpiresAtUtc);
}
