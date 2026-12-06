using Decasoft.DevOpsPlatform.Application.Azure.Changes;
using Decasoft.DevOpsPlatform.Domain.Changes;

namespace Decasoft.DevOpsPlatform.AzureTests;

/// <summary>The assertions of <see cref="ChangeFeedLiveTests"/>, kept apart so CI can test them without Azure.</summary>
internal static class ChangeFeedLiveChecks
{
    public static void SomethingWasRecorded(ChangeIngestionResult total)
    {
        ArgumentNullException.ThrowIfNull(total);
        var message = total.Recorded == 0 && total.Discarded > 0
            ? $"Make a change in the test group first (for example edit a tag): the queue held only discarded noise ({total.Discarded} delivery SAS listings)."
            : "Make a change in the test group first (for example edit a tag).";
        Assert.IsGreaterThan(0, total.Recorded, message);
    }

    public static void NoStoredRowIsNoise(ChangeNoiseRule rule, IEnumerable<ResourceChangeRecord> saved)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(saved);
        var noise = saved.Where(r => rule.IsNoise(AsChange(r))).Select(r => r.EventId).ToList();
        Assert.IsEmpty(noise, $"Stored rows the noise rule should have discarded: {string.Join(", ", noise)}");
    }

    // The token's oid is not stored; null lets the rule judge the row by the fields that are.
    private static ResourceChange AsChange(ResourceChangeRecord record) => new(
        record.EventSource, record.EventId, record.EventType, record.OperationName, record.ResourceUri, record.Status,
        record.OccurredAtUtc, record.CallerPrincipalId, record.CallerPrincipalType, CallerObjectId: null);
}
