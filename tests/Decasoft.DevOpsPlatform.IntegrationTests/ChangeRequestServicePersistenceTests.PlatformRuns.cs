using System.Collections.Concurrent;
using Decasoft.DevOpsPlatform.Application.Azure.Executions;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Settings;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// Run by the platform (DOP-170) over SQL: the reads Run translates to SQL, the run and ledger rows it writes, a lost commit
// answer, and the migration that adds the run's kind.
public sealed partial class ChangeRequestServicePersistenceTests
{
    private const string MigrationBeforePlatformRuns = "20261209011629_RequestsByLastChange";
    private const string PlatformRunsMigration = "PlatformRuns";

    [TestMethod]
    public async Task RunByTheAdminWhoApprovedStoresAPlatformRunTheLedgerBeforeAndAfterAndAVerification()
    {
        var requestId = await ApprovedByAdminAsync();
        await TurnExecutionOnAsync();

        var outcome = await RunAsync(requestId, Guid.NewGuid());

        Assert.AreEqual(PlatformRunOutcome.Succeeded, outcome);
        Assert.AreEqual($"{ChangeRequestRunKind.Platform}|{_adminId}", Assert.ContainsSingle(await InScopeAsync<PlatformDbContext, List<string>>(async db =>
            [.. (await db.Set<ChangeRequestRun>().ToListAsync(TestContext.CancellationToken)).Select(r => $"{r.Kind}|{r.MarkedByUserId}")])));
        var ledger = (await LedgerAsync()).Where(a => a.Action.StartsWith("change_request.run_", StringComparison.Ordinal)).ToList();
        Assert.AreEqual($"{AuditEntry.ChangeRequestRunStarted}:,{AuditEntry.ChangeRequestRunFinished}:{PlatformRunCodes.Succeeded}", string.Join(',', ledger.Select(a => $"{a.Action}:{a.OutcomeCode}")));
        Assert.AreEqual(VerificationStatus.Queued, Assert.ContainsSingle(await InScopeAsync<PlatformDbContext, List<VerificationStatus>>(db =>
            db.Set<RunVerification>().Select(v => v.Status).ToListAsync(TestContext.CancellationToken))));
        Assert.ContainsSingle(_deployments.Deployed);
    }

    [TestMethod]
    public async Task AStartWhoseCommitAnswerWasLostDeploysOnceAndStoresOneRun()
    {
        var requestId = await ApprovedByAdminAsync();
        await TurnExecutionOnAsync();
        _commits.LoseNextAnswer();

        Assert.AreEqual(PlatformRunOutcome.Succeeded, await RunAsync(requestId, Guid.NewGuid()));

        Assert.AreEqual(1, _commits.Lost);
        Assert.ContainsSingle(_deployments.Deployed);
        Assert.ContainsSingle(await InScopeAsync<PlatformDbContext, List<int>>(db => db.Set<ChangeRequestRun>().Select(r => r.Id).ToListAsync(TestContext.CancellationToken)));
        Assert.ContainsSingle((await LedgerAsync()).Where(a => a.Action == AuditEntry.ChangeRequestRunStarted));
    }

    [TestMethod]
    public async Task WhileExecutionIsOffAnAdminWhoApprovedIsOfferedNoRunAndRunIsRefused()
    {
        var requestId = await ApprovedByAdminAsync();
        var auditBefore = await AuditCountAsync();

        var access = await AsAdminAsync(services => services.GetRequiredService<ChangeRequestPlatformRuns>().GetAccessAsync(requestId, TestContext.CancellationToken));
        var error = await Assert.ThrowsExactlyAsync<Domain.Common.DomainException>(() => RunAsync(requestId, Guid.NewGuid()));

        Assert.AreEqual(new PlatformRunAccess(ExecutionOn: false, MayRun: false), access);
        Assert.AreEqual(PlatformRunCodes.ExecutionOff, error.Code);
        Assert.AreEqual(auditBefore, await AuditCountAsync());
        Assert.IsEmpty(_deployments.Deployed);
    }

    // A generated script compiles each migration as one batch, and sqlcmd runs it with QUOTED_IDENTIFIER off (DOP-150).
    [TestMethod]
    public async Task TheMigrationAppliesAsASqlScriptAndARunMarkedBeforeItReadsAsManual()
    {
        var requestId = await ApprovedAsync();
        await MarkRunAsync(_requesterId, requestId, Guid.NewGuid());
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(MigrationBeforePlatformRuns, TestContext.CancellationToken));
        var script = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(db.GetService<IMigrator>().GenerateScript(MigrationBeforePlatformRuns, PlatformRunsMigration)));

        await InScopeAsync<PlatformDbContext>(db => MigrationScript.RunAsSqlcmdAsync(db.Database.GetConnectionString()!, script, TestContext.CancellationToken));

        Assert.IsTrue(
            (await InScopeAsync<PlatformDbContext, IEnumerable<string>>(db => db.Database.GetAppliedMigrationsAsync(TestContext.CancellationToken))).Last().EndsWith($"_{PlatformRunsMigration}", StringComparison.Ordinal),
            "The script recorded the migration as applied.");
        Assert.AreEqual(ChangeRequestRunKind.Manual, Assert.ContainsSingle(await InScopeAsync<PlatformDbContext, List<ChangeRequestRunKind?>>(db =>
            db.Set<ChangeRequestRun>().Select(r => r.Kind).ToListAsync(TestContext.CancellationToken))));
    }

    private async Task<int> ApprovedByAdminAsync()
    {
        var requestId = await SubmittedAsync();
        await DecideAsync(_adminId, requestId, Guid.NewGuid(), approve: true, roles: [AppRoles.Admin]);
        return requestId;
    }

    private Task TurnExecutionOnAsync() =>
        InScopeAsync<SettingStore>(store => store.WriteAsync(
            new SettingWrite<bool>(PlatformSettingDefinitions.PlatformExecution, Guid.NewGuid(), _adminId, 0, true, "The first deploy runs through the platform."),
            TestContext.CancellationToken));

    private async Task<PlatformRunOutcome> RunAsync(int requestId, Guid key)
    {
        var detail = await DetailAsync(requestId);
        var command = new RunRequestCommand(key, requestId, detail.Summary.Version, detail.Versions[^1].BundleHash);
        return await AsAdminAsync(services =>
        {
            services.GetRequiredService<TestStepUpEvidence>().VerifyFor(AppAction.RunRequest, ChangeRequestPlatformRuns.StepUpFor(command), _time.GetUtcNow());
            return services.GetRequiredService<ChangeRequestPlatformRuns>().RunRequestAsync(command, TestContext.CancellationToken);
        });
    }

    private async Task<T> AsAdminAsync<T>(Func<IServiceProvider, Task<T>> operation)
    {
        var result = default(T)!;
        await AsUserAsync(_adminId, [AppRoles.Admin], async services => result = await operation(services));
        return result;
    }

    /// <summary>Azure's what-if at run time: the same as the preview the approval saw, which named no resource.</summary>
    private sealed class AzureNow : IPreviewService
    {
        public Task<PreviewResult> PreviewAsync(PreparedDeployment deployment, CancellationToken cancellationToken) => Task.FromResult(new PreviewResult([]));
    }

    private sealed class RecordedDeployments : IDeploymentExecutor
    {
        public ConcurrentQueue<string> Deployed { get; } = new();

        public Task DeployAsync(ApprovalBundle bundle, CancellationToken cancellationToken)
        {
            Deployed.Enqueue(bundle.Sha256);
            return Task.CompletedTask;
        }
    }
}
