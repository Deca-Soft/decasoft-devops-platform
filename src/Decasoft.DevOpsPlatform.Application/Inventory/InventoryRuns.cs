using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

public sealed record InventoryRunStarted(int InventoryRunId, int Version);

/// <summary>Starting again with the same key returns the same run; finishing a finished run changes nothing.</summary>
public sealed class InventoryRuns(IInventoryRunRepository runs, IUnitOfWork unitOfWork, TimeProvider time)
{
    public async Task<InventoryRunStarted> StartAsync(Guid creationKey, CancellationToken cancellationToken)
    {
        InventoryRun? run = null;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                // A retry after a commit whose answer was lost finds the run the first attempt wrote.
                run = await runs.GetForUpdateByCreationKeyAsync(creationKey, ct).ConfigureAwait(false);
                if (run is null)
                {
                    run = InventoryRun.Start(creationKey, time.GetUtcNow());
                    runs.Add(run);
                }
            },
            cancellationToken).ConfigureAwait(false);

        return run is null
            ? throw new InvalidOperationException("The inventory run was not written.")
            : new InventoryRunStarted(run.Id, run.Version);
    }

    public Task FinishAsync(int inventoryRunId, int expectedVersion, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                var run = await runs.GetForUpdateAsync(inventoryRunId, ct).ConfigureAwait(false)
                    ?? throw new DomainException("inventory.run_not_found", DomainErrorKind.NotFound, "The inventory run doesn't exist.");
                if (run.FinishedAtUtc is not null)
                {
                    return;
                }

                run.Finish(expectedVersion, time.GetUtcNow());
            },
            cancellationToken);
}
