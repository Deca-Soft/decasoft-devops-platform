using Decasoft.DevOpsPlatform.Application.Azure.Changes;
using Decasoft.DevOpsPlatform.Domain.Changes;

namespace Decasoft.DevOpsPlatform.AzureTests;

/// <summary>The assertions of <see cref="ChangeFeedLiveTests"/>, kept apart so CI can test them without Azure.</summary>
internal static class ChangeFeedLiveChecks
{
    public static void SomethingWasRecorded(ChangeIngestionResult total)
    {
        ArgumentNullException.ThrowIfNull(total);
        var message = total.Received > 0 && total.Received == total.Discarded
            ? $"Make a change in the test group first (for example edit a tag): the queue held only discarded noise ({total.Discarded} delivery SAS listings)."
            : $"Make a change in the test group first (for example edit a tag). Received {total.Received}: "
                + $"{total.Duplicates} duplicates, {total.Poisoned} poisoned, {total.Discarded} discarded.";
        Assert.IsGreaterThan(0, total.Recorded, message);
    }

    /// <summary>
    /// Deliberately broader than <see cref="ChangeNoiseRule"/> and independent of it: any stored SAS listing by the
    /// delivery principal on the queue's account fails, whatever its type, status or token oid.
    /// </summary>
    public static void NoDeliverySasListingWasStored(
        Guid deliveryPrincipal, Uri queueUri, ChangeIngestionResult total, IEnumerable<ResourceChangeRecord> saved)
    {
        ArgumentNullException.ThrowIfNull(queueUri);
        ArgumentNullException.ThrowIfNull(total);
        ArgumentNullException.ThrowIfNull(saved);
        var dot = queueUri.Host.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0)
        {
            throw new ArgumentException("The queue URI must be on a storage account host ({account}.queue...).", nameof(queueUri));
        }

        var accountSuffix = $"/providers/Microsoft.Storage/storageAccounts/{queueUri.Host[..dot]}";
        var listings = saved
            .Where(r => string.Equals(r.OperationName, "Microsoft.Storage/storageAccounts/listAccountSas/action", StringComparison.OrdinalIgnoreCase)
                && r.CallerPrincipalId == deliveryPrincipal
                && r.ResourceUri.EndsWith(accountSuffix, StringComparison.OrdinalIgnoreCase))
            .Select(r => $"{r.EventId} (type {r.CallerPrincipalType ?? "none"}, status {r.Status})")
            .ToList();

        var neverFired = total.Discarded == 0 ? "The queue held delivery SAS listings but nothing was discarded. " : string.Empty;
        Assert.IsEmpty(
            listings,
            $"{neverFired}Stored listAccountSas calls by the delivery principal on the queue's account: {string.Join(", ", listings)}. "
                + "Each is either noise the rule missed, or a call the rule kept on purpose (other oid / failed / non-ServicePrincipal): look at it.");
    }
}
