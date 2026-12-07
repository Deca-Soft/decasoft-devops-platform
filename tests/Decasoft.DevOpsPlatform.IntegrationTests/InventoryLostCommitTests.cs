using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// The sync job's writes after a commit whose answer was lost: the real unit of work and execution strategy run them again.
public sealed partial class RemovalApprovalPersistenceTests
{
    [TestMethod]
    public async Task AScanStartWhoseCommitAnswerWasLostLeavesOneRunningScan()
    {
        var runId = await StartRunAsync();

        _commits.LoseNextAnswer();
        var scanId = await InScopeAsync<InventorySync, int>(s => s.StartAsync(GroupA, runId, TestContext.CancellationToken));

        var scans = await InScopeAsync<PlatformDbContext, List<string>>(db => db.Set<InventoryScan>()
            .OrderBy(s => s.Id).Select(s => $"{s.Id}|{s.Status}|{s.InventoryRunId}").ToListAsync(TestContext.CancellationToken));
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"{scanId}|{InventoryScanStatus.Running}|{runId}", string.Join(';', scans));
    }

    [TestMethod]
    public async Task ABatchWhoseCommitAnswerWasLostIsStoredOnce()
    {
        var ct = TestContext.CancellationToken;
        var scanId = await InScopeAsync<InventorySync, int>(async s => await s.StartAsync(GroupA, await StartRunAsync(), ct));

        _commits.LoseNextAnswer();
        var result = await InScopeAsync<InventorySync, InventoryBatchResult>(s => s.ApplyBatchAsync(scanId, GroupA, Sites(GroupA, 3), ct));

        var rows = await InScopeAsync<PlatformDbContext, List<int>>(db => db.Set<InventoryItem>().Select(i => i.LastScanId).ToListAsync(ct));
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual(3, result.Added + result.Updated + result.Skipped, "Every resource of the batch counts as seen.");
        Assert.AreEqual($"{scanId},{scanId},{scanId}", string.Join(',', rows));
    }

    [TestMethod]
    public async Task AScanFailureWhoseCommitAnswerWasLostIsRecordedWithItsApprovalExpired()
    {
        var ct = TestContext.CancellationToken;
        var adminId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [], ct));
        await RunScanAsync(GroupA, 10);
        await Assert.ThrowsExactlyAsync<DomainException>(() => RunScanAsync(GroupA, 4));
        await ApproveAsync(adminId, (await ListAsync()).Refusals.Single());
        var scanId = await InScopeAsync<InventorySync, int>(async s => await s.StartAsync(GroupA, await StartRunAsync(), ct));

        _commits.LoseNextAnswer();
        await InScopeAsync<InventorySync>(s => s.FailAsync(scanId, 0, InventoryScan.ScanErrorCode, ct));

        var scan = await InScopeAsync<PlatformDbContext, string>(db => db.Set<InventoryScan>().Where(s => s.Id == scanId).Select(s => $"{s.Status}|{s.FailureCode}").SingleAsync(ct));
        var refusal = await InScopeAsync<PlatformDbContext, InventoryRemovalRefusalStatus>(db => db.Set<InventoryRemovalRefusal>().Select(r => r.Status).SingleAsync(ct));
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"{InventoryScanStatus.Failed}|{InventoryScan.ScanErrorCode}", scan);
        Assert.AreEqual(InventoryRemovalRefusalStatus.Expired, refusal);
    }

    [TestMethod]
    public async Task ARunFinishWhoseCommitAnswerWasLostIsFinishedOnce()
    {
        var ct = TestContext.CancellationToken;
        var run = await InScopeAsync<InventoryRuns, InventoryRunStarted>(runs => runs.StartAsync(Guid.NewGuid(), ct));

        _commits.LoseNextAnswer();
        await InScopeAsync<InventoryRuns>(runs => runs.FinishAsync(run.InventoryRunId, run.Version, ct));

        var stored = await InScopeAsync<PlatformDbContext, string>(db => db.Set<InventoryRun>()
            .Where(r => r.Id == run.InventoryRunId).Select(r => $"{r.FinishedAtUtc != null}|{r.Version}").SingleAsync(ct));
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"True|{run.Version + 1}", stored);
    }

    [TestMethod]
    public async Task ACompletionWhoseCommitAnswerWasLostUsesItsApprovalOnceAndReturnsWhatItRemoved()
    {
        var ct = TestContext.CancellationToken;
        var adminId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [], ct));
        await RunScanAsync(GroupA, 10);
        await Assert.ThrowsExactlyAsync<DomainException>(() => RunScanAsync(GroupA, 4));
        await ApproveAsync(adminId, (await ListAsync()).Refusals.Single());
        var runId = await StartRunAsync();
        var scanId = await InScopeAsync<InventorySync, int>(s => s.StartAsync(GroupA, runId, ct));
        await InScopeAsync<InventorySync, InventoryBatchResult>(s => s.ApplyBatchAsync(scanId, GroupA, Sites(GroupA, 4), ct));

        _commits.LoseNextAnswer();
        var removed = await InScopeAsync<InventorySync, int>(s => s.CompleteAsync(scanId, GroupA, 4, ct));

        var uses = (await LedgerAsync()).Where(a => a.Action == AuditEntry.InventoryRemovalApprovalUsed).Select(a => a.InventoryRunId).ToList();
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual(6, removed);
        Assert.AreEqual(4, await RowsAsync());
        Assert.AreEqual($"{runId}", string.Join(',', uses), "One ledger row for the approval's one use.");
    }

    [TestMethod]
    public async Task ARemovalApprovalWhoseCommitAnswerWasLostIsRecordedOnce()
    {
        var ct = TestContext.CancellationToken;
        var adminId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [], ct));
        await RunScanAsync(GroupA, 10);
        await Assert.ThrowsExactlyAsync<DomainException>(() => RunScanAsync(GroupA, 4));
        var seen = (await ListAsync()).Refusals.Single();

        _commits.LoseNextAnswer();
        await ApproveAsync(adminId, seen);

        var approved = (await ListAsync()).Refusals.Single();
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"{InventoryRemovalRefusalStatus.Approved}|{seen.Version + 1}", $"{approved.Status}|{approved.Version}");
        Assert.AreEqual(AuditEntry.InventoryRemovalApproved, Assert.ContainsSingle(await LedgerAsync()).Action);
    }

    [TestMethod]
    public async Task AnUnconfiguredRemovalWhoseCommitAnswerWasLostReturnsTheGroupsItRemoved()
    {
        var runId = await StartRunAsync();
        await ScanAsync(GroupA, 10, runId);
        await ScanAsync(GroupB, 1, runId);
        var removingIn = await StartRunAsync();

        _commits.LoseNextAnswer();
        var removals = await RemoveUnconfiguredAsync(removingIn);

        var records = await InScopeAsync<PlatformDbContext, int>(db => db.Set<InventoryScan>()
            .CountAsync(s => s.Kind == InventoryScanKind.Removal && s.InventoryRunId == removingIn, TestContext.CancellationToken));
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual("rg-b:1", string.Join(';', removals.Select(r => $"{r.ResourceGroup}:{r.ItemsRemoved}")), "The coordinator logs what the run removed.");
        Assert.AreEqual(1, records);
        Assert.AreEqual(10, await RowsAsync());
    }

    private static IReadOnlyList<InventoryResource> Sites(ResourceGroupScope scope, int count) =>
        [.. Enumerable.Range(0, count).Select(n => new InventoryResource(
            $"/subscriptions/{scope.SubscriptionId}/resourceGroups/{scope.ResourceGroupName}/providers/Microsoft.Web/sites/site-{n}",
            $"{scope.ResourceGroupName}-{n}", "Microsoft.Web/sites", "westeurope", new Dictionary<string, string>()))];
}
