using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Inventory;

/// <summary>
/// One pass of the sync job over the configured groups. Finished only once every group and the removal step ran, so an
/// interrupted run never counts as the latest.
/// </summary>
public sealed class InventoryRun
{
    public const string VersionConflictCode = "inventory.run_version_conflict";

    private InventoryRun()
    {
    }

    public int Id { get; private set; }

    /// <summary>Created by the job before the insert, so a retried insert finds the run it already wrote.</summary>
    public Guid CreationKey { get; private set; }

    public DateTimeOffset StartedAtUtc { get; private set; }

    public DateTimeOffset? FinishedAtUtc { get; private set; }

    public int Version { get; private set; }

    public static InventoryRun Start(Guid creationKey, DateTimeOffset startedAtUtc)
    {
        if (creationKey == Guid.Empty)
        {
            throw new DomainException("inventory.run_key_required", DomainErrorKind.Validation, "An inventory run needs a creation key.");
        }

        return new InventoryRun
        {
            CreationKey = creationKey,
            StartedAtUtc = startedAtUtc.ToUniversalTime(),
        };
    }

    public void Finish(int expectedVersion, DateTimeOffset finishedAtUtc)
    {
        if (expectedVersion != Version)
        {
            throw new DomainException(VersionConflictCode, DomainErrorKind.Conflict, "The inventory run was changed after it was read.");
        }

        if (FinishedAtUtc is not null)
        {
            throw new DomainException("inventory.run_finished", DomainErrorKind.Conflict, "This inventory run has already finished.");
        }

        FinishedAtUtc = finishedAtUtc.ToUniversalTime();
        Version++;
    }
}
