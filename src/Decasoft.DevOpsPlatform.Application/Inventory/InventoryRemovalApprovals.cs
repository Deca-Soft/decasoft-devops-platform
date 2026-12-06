using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <param name="ResourceGroup">Null, as <see cref="SubscriptionId"/>, for the unconfigured groups; otherwise from Azure: untrusted text.</param>
public sealed record InventoryRemovalRefusalDto(
    int InventoryRemovalRefusalId,
    int Version,
    InventoryRemovalGuard Guard,
    Guid? SubscriptionId,
    string? ResourceGroup,
    int Total,
    int Removing,
    InventoryRemovalRefusalStatus Status,
    DateTimeOffset RefusedAtUtc,
    DateTimeOffset? ApprovedAtUtc,
    DateTimeOffset? ApprovalExpiresAtUtc);

/// <param name="CanApprove">Whether the current user may approve; the approval is checked again when made.</param>
/// <param name="MoreThanListed">Only the first <see cref="InventoryScan.LatestPerGroupMaxCount"/> are listed.</param>
public sealed record InventoryRemovalRefusalsDto(IReadOnlyList<InventoryRemovalRefusalDto> Refusals, bool CanApprove, bool MoreThanListed);

public sealed class InventoryRemovalApprovals(
    IInventoryRemovalRefusalRepository refusals,
    IInventoryRunRepository runs,
    IAuditEntryRepository audit,
    IUnitOfWork unitOfWork,
    IAuthorizer authorizer,
    ICurrentUser user,
    TimeProvider time)
{
    public async Task<InventoryRemovalRefusalsDto> ListOpenAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadInventory);
        var open = await refusals.ListOpenAsync(InventoryRemovalProjections.Refusal, cancellationToken).ConfigureAwait(false);
        return new InventoryRemovalRefusalsDto(
            [.. open.Take(InventoryScan.LatestPerGroupMaxCount)],
            authorizer.IsAllowed(AppAction.ApproveInventoryRemoval),
            MoreThanListed: open.Count > InventoryScan.LatestPerGroupMaxCount);
    }

    /// <param name="approvalKey">Created by the page once per click, so a retried approval is recognised as the same one.</param>
    public async Task ApproveAsync(int inventoryRemovalRefusalId, int expectedVersion, Guid approvalKey, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ApproveInventoryRemoval);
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

// Property access and constructors only: the repository translates it to SQL.
internal static class InventoryRemovalProjections
{
    public static readonly Expression<Func<InventoryRemovalRefusal, InventoryRemovalRefusalDto>> Refusal = r =>
        new InventoryRemovalRefusalDto(r.Id, r.Version, r.Guard, r.SubscriptionId, r.ResourceGroup, r.Total, r.Removing, r.Status, r.RefusedAtUtc, r.ApprovedAtUtc, r.ApprovalExpiresAtUtc);
}
