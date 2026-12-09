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

// Run by the platform (DOP-170) over SQL: the reads Run translates to SQL, the run, job and ledger rows it writes, a lost commit
// answer at the start and at the job's finish, and the migration that adds the run's kind and the platform runs.
public sealed partial class ChangeRequestServicePersistenceTests
{
    private const string MigrationBeforePlatformRuns = "20261209011629_RequestsByLastChange";
    private const string PlatformRunsMigration = "PlatformRuns";

    [TestMethod]
    public async Task RunByTheAdminWhoApprovedQueuesAPlatformRunWithItsLedgerEntryAndWakesTheJob()
    {
        var requestId = await ApprovedByAdminAsync();
        await TurnExecutionOnAsync();
        var wakesBefore = _wakes.Count;

        await RunAsync(requestId, Guid.NewGuid());

        Assert.AreEqual($"{ChangeRequestRunKind.Platform}|{_adminId}", Assert.ContainsSingle(await InScopeAsync<PlatformDbContext, List<string>>(async db =>
            [.. (await db.Set<ChangeRequestRun>().ToListAsync(TestContext.CancellationToken)).Select(r => $"{r.Kind}|{r.MarkedByUserId}")])));
        Assert.AreEqual($"{PlatformRunStatus.Queued}|{_adminId}", Assert.ContainsSingle(await PlatformRunRowsAsync()));
        Assert.AreEqual(AuditEntry.ChangeRequestRunStarted, Assert.ContainsSingle((await LedgerAsync()).Where(a => a.Action.StartsWith("change_request.run_", StringComparison.Ordinal))).Action);
        Assert.AreEqual(wakesBefore + 1, _wakes.Count);
        Assert.IsEmpty(_deployments.Sent);
    }

    [TestMethod]
    public async Task AStartWhoseCommitAnswerWasLostDeploysOnceAndStoresOneRun()
    {
        var requestId = await ApprovedByAdminAsync();
        await TurnExecutionOnAsync();
        _commits.LoseNextAnswer();

        await RunAsync(requestId, Guid.NewGuid());
        await StepAsync();
        await StepAsync();

        Assert.AreEqual(1, _commits.Lost);
        Assert.ContainsSingle(_deployments.Sent);
        Assert.ContainsSingle(await InScopeAsync<PlatformDbContext, List<int>>(db => db.Set<ChangeRequestRun>().Select(r => r.Id).ToListAsync(TestContext.CancellationToken)));
        Assert.ContainsSingle(await PlatformRunRowsAsync());
        Assert.ContainsSingle((await LedgerAsync()).Where(a => a.Action == AuditEntry.ChangeRequestRunStarted));
    }

    [TestMethod]
    public async Task TheJobSendsTheDeploymentOnceFollowsItAndRecordsAzuresAnswerWithTheCheckAfterIt()
    {
        var requestId = await ApprovedByAdminAsync();
        await TurnExecutionOnAsync();
        await RunAsync(requestId, Guid.NewGuid());

        await StepAsync();
        await StepAsync();
        var whileDeploying = Assert.ContainsSingle(await PlatformRunRowsAsync());
        _deployments.End();
        await StepAsync();

        Assert.AreEqual($"{PlatformRunStatus.Running}|{_adminId}", whileDeploying);
        Assert.ContainsSingle(_deployments.Sent);
        Assert.AreEqual($"{PlatformRunStatus.Finished}|{_adminId}", Assert.ContainsSingle(await PlatformRunRowsAsync()));
        var ledger = (await LedgerAsync()).Where(a => a.Action.StartsWith("change_request.run_", StringComparison.Ordinal)).ToList();
        Assert.AreEqual($"{AuditEntry.ChangeRequestRunStarted}:,{AuditEntry.ChangeRequestRunFinished}:{PlatformRunCodes.Succeeded}", string.Join(',', ledger.Select(a => $"{a.Action}:{a.OutcomeCode}")));
        Assert.AreEqual(VerificationStatus.Queued, Assert.ContainsSingle(await VerificationStatusesAsync()));
    }

    [TestMethod]
    public async Task AFinishWhoseCommitAnswerWasLostRecordsTheEndAndItsCheckOnce()
    {
        var requestId = await ApprovedByAdminAsync();
        await TurnExecutionOnAsync();
        await RunAsync(requestId, Guid.NewGuid());
        await StepAsync();
        _deployments.End();
        var claimed = await ClaimPlatformRunAsync();
        _commits.LoseNextAnswer();

        await InScopeAsync<PlatformRunResults>(results => results.FinishAsync(claimed!, PlatformRunCodes.Succeeded, azureErrorCode: null, TestContext.CancellationToken));

        Assert.AreEqual(1, _commits.Lost);
        Assert.ContainsSingle((await LedgerAsync()).Where(a => a.Action == AuditEntry.ChangeRequestRunFinished));
        Assert.ContainsSingle(await VerificationStatusesAsync());
        Assert.AreEqual($"{PlatformRunStatus.Finished}|{_adminId}", Assert.ContainsSingle(await PlatformRunRowsAsync()));
    }

    [TestMethod]
    public async Task AnAzureRefusalReturnsTheRequestToApprovedAndItsAttemptToNotRun()
    {
        var requestId = await ApprovedByAdminAsync();
        await TurnExecutionOnAsync();
        await RunAsync(requestId, Guid.NewGuid());
        _deployments.SendFailure = new ExecutionFailedException(PlatformRunCodes.AzureRefused, "AuthorizationFailed");

        await StepAsync();

        Assert.AreEqual(Domain.Requests.ChangeRequestStatus.Approved, (await DetailAsync(requestId)).Summary.Status);
        Assert.AreEqual("|", Assert.ContainsSingle(await InScopeAsync<PlatformDbContext, List<string>>(async db =>
            [.. (await db.Set<ChangeRequestRun>().ToListAsync(TestContext.CancellationToken)).Select(r => $"{r.Kind}|{r.MarkedByUserId}")])));
        Assert.AreEqual("AuthorizationFailed", Assert.ContainsSingle(await InScopeAsync<PlatformDbContext, List<string?>>(db =>
            db.Set<PlatformRun>().Select(r => r.AzureErrorCode).ToListAsync(TestContext.CancellationToken))));
        Assert.IsEmpty(await VerificationStatusesAsync());
    }

    [TestMethod]
    public async Task ACheckStillOpenWhenTheRunEndsIsReplacedByTheCheckAfterIt()
    {
        var requestId = await ApprovedByAdminAsync();
        await TurnExecutionOnAsync();
        await RunAsync(requestId, Guid.NewGuid());
        await StepAsync();
        // As a Verify again that raced the start would have left it.
        await InScopeAsync<PlatformDbContext>(async db =>
        {
            var run = await db.Set<ChangeRequestRun>().SingleAsync(TestContext.CancellationToken);
            db.Add(RunVerification.Queue(Guid.NewGuid(), requestId, run.VersionNumber, run.Attempt, run.BundleHash, _adminId, _time.GetUtcNow()));
            await db.SaveChangesAsync(TestContext.CancellationToken);
        });
        _deployments.End();

        await StepAsync();

        CollectionAssert.AreEquivalent(new[] { VerificationStatus.NotFinished, VerificationStatus.Queued }, await VerificationStatusesAsync());
    }

    [TestMethod]
    public async Task AnOpenRunHoldsTheRequestUntilItsExpiryAsThePageReadsIt()
    {
        var requestId = await ApprovedByAdminAsync();
        await TurnExecutionOnAsync();
        await RunAsync(requestId, Guid.NewGuid());
        var (status, expiresAtUtc) = await InScopeAsync<PlatformDbContext, (PlatformRunStatus, DateTimeOffset)>(async db =>
        {
            var run = await db.Set<PlatformRun>().SingleAsync(TestContext.CancellationToken);
            return (run.Status, run.ExpiresAtUtc);
        });
        var instants = new[] { expiresAtUtc.AddTicks(-1), expiresAtUtc, expiresAtUtc.AddTicks(1) };

        var held = new List<bool>();
        foreach (var now in instants)
        {
            held.Add(await InScopeAsync<IPlatformRunRepository, bool>(runs => runs.AnyOpenForRequestAsync(requestId, now, TestContext.CancellationToken)));
        }

        Assert.AreEqual("True,False,False", string.Join(',', held));
        CollectionAssert.AreEqual(
            instants.Select(now => PlatformRun.Expiry.IsOpen(PlatformRun.Expiry.StatusAt(status, expiresAtUtc, now))).ToList(), held, "The page's reading of the same run.");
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
        Assert.IsEmpty(await PlatformRunRowsAsync());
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

    private async Task RunAsync(int requestId, Guid key)
    {
        var detail = await DetailAsync(requestId);
        var command = new RunRequestCommand(key, requestId, detail.Summary.Version, detail.Versions[^1].BundleHash);
        await AsAdminAsync(async services =>
        {
            services.GetRequiredService<TestStepUpEvidence>().VerifyFor(AppAction.RunRequest, ChangeRequestPlatformRuns.StepUpFor(command), _time.GetUtcNow());
            await services.GetRequiredService<ChangeRequestPlatformRuns>().RunRequestAsync(command, TestContext.CancellationToken);
            return true;
        });
    }

    private Task<ClaimedPlatformRun?> ClaimPlatformRunAsync() =>
        InScopeAsync<PlatformRunJobRuns, ClaimedPlatformRun?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken));

    /// <summary>One step of the job's pass for the oldest open run, as <see cref="PlatformRunWorker"/> takes it, each write in its own scope.</summary>
    private async Task StepAsync()
    {
        var claimed = await ClaimPlatformRunAsync() ?? throw new InvalidOperationException("No platform run to step.");
        PlatformRunStep step;
        try
        {
            step = await InScopeAsync<PlatformRunExecution, PlatformRunStep>(execution => execution.StepAsync(claimed, TestContext.CancellationToken));
        }
        catch (ExecutionFailedException error)
        {
            await InScopeAsync<PlatformRunResults>(results => results.FinishAsync(claimed, error.FailureCode, error.AzureErrorCode, TestContext.CancellationToken));
            return;
        }

        if (step.SentNow)
        {
            await InScopeAsync<PlatformRunResults>(results => results.MarkSentAsync(claimed, TestContext.CancellationToken));
        }

        if (step.Progress is { Ended: true } progress)
        {
            await InScopeAsync<PlatformRunResults>(results => results.FinishAsync(
                claimed, progress.Succeeded ? PlatformRunCodes.Succeeded : PlatformRunCodes.DeploymentFailed, progress.AzureErrorCode, TestContext.CancellationToken));
        }
    }

    private Task<List<string>> PlatformRunRowsAsync() =>
        InScopeAsync<PlatformDbContext, List<string>>(async db =>
            [.. (await db.Set<PlatformRun>().OrderBy(r => r.Id).ToListAsync(TestContext.CancellationToken)).Select(r => $"{r.Status}|{r.RequestedByUserId}")]);

    private Task<List<VerificationStatus>> VerificationStatusesAsync() =>
        InScopeAsync<PlatformDbContext, List<VerificationStatus>>(db => db.Set<RunVerification>().OrderBy(v => v.Id).Select(v => v.Status).ToListAsync(TestContext.CancellationToken));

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

    /// <summary>The execution identity's Azure: a send tags the stack with the run and leaves it deploying until a test ends it.</summary>
    private sealed class RecordedDeployments : IDeploymentExecutor
    {
        private readonly ConcurrentDictionary<Guid, string> _stacks = new();

        public ConcurrentQueue<string> Sent { get; } = new();

        public ExecutionFailedException? SendFailure { get; set; }

        public Task CheckSignInAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StartAsync(ApprovalBundle bundle, Guid runKey, CancellationToken cancellationToken)
        {
            if (SendFailure is { } failure)
            {
                return Task.FromException(failure);
            }

            Sent.Enqueue(bundle.Sha256);
            _stacks[runKey] = "deploying";
            return Task.CompletedTask;
        }

        public Task<DeploymentProgress?> ReadAsync(DeploymentStackTarget target, Guid runKey, CancellationToken cancellationToken) =>
            Task.FromResult(_stacks.TryGetValue(runKey, out var state) ? new DeploymentProgress(state, AzureErrorCode: null) : null);

        public void End()
        {
            foreach (var key in _stacks.Keys)
            {
                _stacks[key] = "succeeded";
            }
        }
    }
}
