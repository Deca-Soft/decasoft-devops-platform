using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// The real unit of work and execution strategy run the operation again after a commit whose answer was lost (DOP-136).
public sealed partial class ChangeRequestServicePersistenceTests
{
    [TestMethod]
    public async Task ACreateWhoseCommitAnswerWasLostLeavesOneRequestAndOneAuditRow()
    {
        var key = Guid.NewGuid();
        var environmentVersion = await EnvironmentVersionAsync();

        _commits.LoseNextAnswer();
        var requestId = await CreateAsync(key);

        var ledger = await LedgerAsync();
        var requests = await InScopeAsync<PlatformDbContext, List<int>>(db => db.Set<ChangeRequest>().Select(r => r.Id).ToListAsync(TestContext.CancellationToken));
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"{requestId}", string.Join(',', requests));
        Assert.AreEqual(1, ledger.Count(e => e.CreationKey == key));
        Assert.AreEqual(environmentVersion + 1, await EnvironmentVersionAsync(), "The environment was held for the request once.");
    }

    [TestMethod]
    public async Task AnApprovalWhoseCommitAnswerWasLostIsRecordedOnce()
    {
        var requestId = await SubmittedAsync();
        var before = (await DetailAsync(requestId)).Summary.Version;
        var key = Guid.NewGuid();

        _commits.LoseNextAnswer();
        await DecideAsync(_approverId, requestId, key, approve: true);

        var after = await DetailAsync(requestId);
        var ledger = await LedgerAsync();
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"{ChangeRequestStatus.Approved}|{before + 1}|1", $"{after.Summary.Status}|{after.Summary.Version}|{after.Decisions.Count}");
        Assert.AreEqual(1, ledger.Count(e => e.CreationKey == key));
    }

    [TestMethod]
    public async Task APreviewResultWhoseCommitAnswerWasLostIsStoredOnce()
    {
        var requestId = await CreateAsync(Guid.NewGuid());
        await AddVersionAsync(requestId, Guid.NewGuid());
        var (previewRunId, version) = await RunningPreviewAsync(requestId);
        var auditBefore = await AuditCountAsync();

        _commits.LoseNextAnswer();
        await InScopeAsync<PreviewRuns>(runs => runs.SucceedAsync(previewRunId, version, new PreviewResult(
        [
            new PredictedChange("/subscriptions/x/resourceGroups/rg-billing-dev/providers/Microsoft.Storage/storageAccounts/stbilling01", PredictedChangeKind.Create, null),
            new PredictedChange("/subscriptions/x/resourceGroups/rg-billing-dev/providers/Microsoft.Storage/storageAccounts/old", PredictedChangeKind.Delete, null),
        ]), TestContext.CancellationToken));

        var stored = await InScopeAsync<PlatformDbContext, string>(async db =>
        {
            var run = await db.Set<PreviewRun>().Where(r => r.Id == previewRunId).Select(r => new { r.Status, r.Version, r.CreateCount, r.DeleteCount }).SingleAsync(TestContext.CancellationToken);
            var changes = await db.Set<PreviewRunChange>().CountAsync(c => c.PreviewRunId == previewRunId, TestContext.CancellationToken);
            return $"{run.Status}|{run.Version}|{run.CreateCount}|{run.DeleteCount}|{changes}";
        });
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"{PreviewRunStatus.Succeeded}|{version + 1}|1|1|2", stored);
        Assert.AreEqual(auditBefore, await AuditCountAsync(), "A preview's result writes no audit row.");
    }

    private async Task<(int PreviewRunId, int Version)> RunningPreviewAsync(int requestId)
    {
        var version = (await DetailAsync(requestId)).Versions[^1];
        var run = PreviewRun.Queue(
            Guid.NewGuid(), requestId, version.Number, version.BundleHash, _requesterId, PreviewDeployment.Write(Inputs(requestId), StackSettings.Default), _time.GetUtcNow());
        run.Start(run.Version, Guid.NewGuid(), _time.GetUtcNow());
        await AsUserAsync(_requesterId, [AppRoles.Requester], async services =>
        {
            services.GetRequiredService<IPreviewRunRepository>().Add(run);
            await services.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
        });
        return (run.Id, run.Version);
    }
}
