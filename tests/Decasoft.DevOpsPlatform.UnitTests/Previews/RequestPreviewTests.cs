using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.UnitTests.Blueprints;
using Decasoft.DevOpsPlatform.UnitTests.Deployments;
using Decasoft.DevOpsPlatform.UnitTests.Inventory;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Previews;

// The queue command and the job's pass together, over fakes that commit like the database.
[TestClass]
public sealed class RequestPreviewTests
{
    private const int Requester = 7;
    private const int OtherRequester = 8;
    private const int Approver = 9;
    private const string AzureText = "The template's value s3cr3t-marker of stbilling01 is invalid";

    private static readonly DateTimeOffset At = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
    private static readonly string BundleHash = DeploymentFixture.Generate(DeploymentFixture.Prepare()).Bundle.Sha256;

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task TheRunAndItsAuditEntryAreCommittedBeforeAzureIsCalled()
    {
        var setup = new Setup();

        var previewRunId = await setup.QueueAsync();
        var callsAfterQueue = setup.Preview.Calls.Count;
        var pass = await setup.RunPassAsync(TestContext.CancellationToken);

        Assert.AreEqual(0, callsAfterQueue, "Queueing makes no Azure call.");
        Assert.AreEqual(1, setup.Trigger.Requests, "The job is woken after the commit.");
        Assert.AreEqual("True", string.Join(',', setup.Preview.AuditCommittedAtCall), "The run's audit entry was committed when Azure was called.");
        var entry = setup.Store.Audit.Single();
        Assert.AreEqual(
            $"{AuditEntry.ChangeRequestPreviewQueued}|{Requester}|{DeploymentFixture.RequestId}|1|{BundleHash}|{previewRunId}",
            $"{entry.Action}|{entry.ActorUserId}|{entry.ChangeRequestId}|{entry.ChangeRequestVersion}|{entry.BundleHash}|{entry.PreviewRunId}");
        Assert.AreEqual($"{PreviewPassEnd.Ran}|1", $"{pass.End}|{pass.Previewed}");
    }

    [TestMethod]
    public async Task ARefusedQueueLeavesNoRunNoEntryAndWakesNoOne()
    {
        var setup = new Setup();
        setup.Store.Requests.Clear();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.QueueAsync());
        await setup.RunPassAsync(TestContext.CancellationToken);

        Assert.AreEqual(PreviewErrorCodes.RequestNotFound, error.Code);
        Assert.AreEqual("0|0|0|0", $"{setup.Store.Runs.Count}|{setup.Store.Audit.Count}|{setup.Preview.Calls.Count}|{setup.Trigger.Requests}");
    }

    [TestMethod]
    public async Task ARunThatCrashedAndIsOlderThanItsTimeoutReadsAsFailed()
    {
        var setup = new Setup();
        var previewRunId = await setup.QueueAsync();
        // The job took the run and its process stopped before any result.
        await setup.Runs.ClaimNextAsync(Guid.NewGuid(), TestContext.CancellationToken);

        setup.Time.Advance(PreviewRun.Timeout - TimeSpan.FromSeconds(1));
        var beforeTimeout = await setup.ReadAsync(Requester);
        setup.Time.Advance(TimeSpan.FromSeconds(1));
        var afterTimeout = await setup.ReadAsync(Requester);

        Assert.AreEqual($"{previewRunId}|{PreviewRunStatus.Running}", $"{beforeTimeout!.PreviewRunId}|{beforeTimeout.Status}");
        Assert.AreEqual(
            $"{PreviewRunStatus.Failed}|{PreviewFailureCodes.TimedOut}|||",
            $"{afterTimeout!.Status}|{afterTimeout.FailureCode}|{afterTimeout.Counts}|{afterTimeout.HasDelete}|{afterTimeout.AzureErrorCode}");
    }

    [TestMethod]
    public async Task AQueuedRunOlderThanItsTimeoutReadsAsFailedAndIsNeverSentToAzure()
    {
        var setup = new Setup();
        await setup.QueueAsync();

        setup.Time.Advance(PreviewRun.Timeout);
        var pass = await setup.RunPassAsync(TestContext.CancellationToken);
        var read = await setup.ReadAsync(Requester);

        Assert.AreEqual(0, pass.Previewed);
        Assert.IsEmpty(setup.Preview.Calls);
        Assert.AreEqual($"{PreviewRunStatus.Failed}|{PreviewFailureCodes.TimedOut}", $"{read!.Status}|{read.FailureCode}");
    }

    [TestMethod]
    public async Task AWhatIfThatOutlivesTheRunIsCutOffAndRecordedAsTimedOut()
    {
        var setup = new Setup();
        await setup.QueueAsync();
        var hanging = new TaskCompletionSource();
        var preview = new HangingPreview(hanging);
        var worker = setup.Worker(preview);

        var pass = worker.RunAsync(TestLeases.Timing, TestContext.CancellationToken);
        await hanging.Task.WaitAsync(TestContext.CancellationToken);
        setup.Time.Advance(TestLeases.Timing.Duration / 2);
        await pass;

        var run = setup.Store.Runs.Single();
        Assert.AreEqual($"{PreviewRunStatus.Failed}|{PreviewFailureCodes.TimedOut}", $"{run.Status}|{run.FailureCode}");
    }

    [TestMethod]
    public async Task ASucceededPreviewStoresCountsTheDeleteFlagAndTheResourceIds()
    {
        var setup = new Setup();
        setup.Preview.Answer = _ => new PreviewResult(
        [
            new PredictedChange("/subscriptions/x/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/stbilling01", PredictedChangeKind.Create, null),
            new PredictedChange("/subscriptions/x/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/old", PredictedChangeKind.Delete, null),
            new PredictedChange("/subscriptions/x/resourceGroups/rg/providers/Microsoft.Web/sites/app", PredictedChangeKind.Unsupported, AzureText),
        ]);
        await setup.QueueAsync();

        await setup.RunPassAsync(TestContext.CancellationToken);
        var read = await setup.ReadAsync(Requester);

        Assert.AreEqual(PreviewRunStatus.Succeeded, read!.Status);
        Assert.AreEqual(new PreviewCountsDto(Create: 1, Delete: 1, Deploy: 0, Ignore: 0, Modify: 0, NoChange: 0, Unsupported: 1, Unknown: 0), read.Counts);
        Assert.IsTrue(read.HasDelete);
        Assert.AreEqual("Delete old;Create stbilling01;Unsupported app", string.Join(';', read.Changes.Select(c => $"{c.Kind} {c.ResourceId[(c.ResourceId.LastIndexOf('/') + 1)..]}")));
        Assert.IsFalse(Stored(setup.Store.Runs.Single()).Contains("s3cr3t-marker", StringComparison.Ordinal), "The unsupported reason is Azure text and is not kept.");
    }

    [TestMethod]
    public async Task NoAzureMessageTextIsStoredOrLogged()
    {
        var setup = new Setup();
        var leaked = new Setup();
        setup.Preview.Answer = _ => throw new PreviewFailedException(PreviewFailureCodes.AzureError, azureErrorCode: "InvalidTemplateDeployment");
        // An adapter that let Azure's own exception through, message and all.
        leaked.Preview.Answer = _ => throw new global::Azure.RequestFailedException(400, AzureText, "InvalidTemplateDeployment", null);
        await setup.QueueAsync();
        await leaked.QueueAsync();

        await setup.RunPassAsync(TestContext.CancellationToken);
        await leaked.RunPassAsync(TestContext.CancellationToken);

        var refused = setup.Store.Runs.Single();
        var crashed = leaked.Store.Runs.Single();
        Assert.AreEqual($"{PreviewRunStatus.Failed}|{PreviewFailureCodes.AzureError}|InvalidTemplateDeployment", $"{refused.Status}|{refused.FailureCode}|{refused.AzureErrorCode}");
        Assert.AreEqual($"{PreviewRunStatus.Failed}|{PreviewFailureCodes.Error}|", $"{crashed.Status}|{crashed.FailureCode}|{crashed.AzureErrorCode}");
        Assert.IsFalse(Stored(crashed).Contains("marker", StringComparison.Ordinal));
        Assert.IsFalse(leaked.Log.Entries.Any(entry => entry.State.Any(pair => $"{pair.Value}".Contains("marker", StringComparison.Ordinal))), "No log line carries the message.");
        Assert.IsTrue(leaked.Log.Entries.All(entry => entry.Exception is null), "No log line carries the exception, whose message is Azure's.");
    }

    [TestMethod]
    public async Task AFailureCarryingMessageTextAsItsCodeStoresNoCode()
    {
        var setup = new Setup();
        setup.Preview.Answer = _ => throw new PreviewFailedException(PreviewFailureCodes.AzureError, azureErrorCode: AzureText);
        await setup.QueueAsync();

        await setup.RunPassAsync(TestContext.CancellationToken);

        var run = setup.Store.Runs.Single();
        Assert.AreEqual($"{PreviewFailureCodes.AzureError}|", $"{run.FailureCode}|{run.AzureErrorCode}");
        Assert.IsFalse(Stored(run).Contains("marker", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task TheSameCommandQueuedTwiceIsOneRunAndOneEntry()
    {
        var setup = new Setup();
        var key = Guid.NewGuid();

        var first = await setup.QueueAsync(key);
        var second = await setup.QueueAsync(key);

        Assert.AreEqual(first, second);
        Assert.AreEqual("1|1", $"{setup.Store.Runs.Count}|{setup.Store.Audit.Count}");
    }

    [TestMethod]
    public async Task OnlyTheVersionsAuthorQueuesItsPreview()
    {
        var setup = new Setup();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.QueueAsync(user: new PreviewUser(OtherRequester, AppRoles.Requester)));

        Assert.AreEqual($"{PreviewErrorCodes.NotAuthor}|{DomainErrorKind.Forbidden}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual("0|0", $"{setup.Store.Runs.Count}|{setup.Store.Audit.Count}");
    }

    [TestMethod]
    public async Task AViewerCanNotQueueAPreview()
    {
        var setup = new Setup();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.QueueAsync(user: new PreviewUser(Requester, AppRoles.Viewer)));

        Assert.AreEqual(AuthErrorCodes.Forbidden, error.Code);
        Assert.IsEmpty(setup.Store.Runs);
    }

    [TestMethod]
    public async Task InputsThatAreNotTheVersionsBundleAreRefused()
    {
        var setup = new Setup();
        var other = DeploymentFixture.Inputs(DeploymentFixture.Values(sku: "Standard_ZRS"));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.QueueAsync(inputs: other));

        Assert.AreEqual(PreviewErrorCodes.BundleMismatch, error.Code);
        Assert.IsEmpty(setup.Store.Runs);
    }

    [TestMethod]
    public async Task ARunWhoseBundleNoLongerHashesTheSameNeverReachesAzure()
    {
        var setup = new Setup();
        await setup.QueueAsync();
        var run = setup.Store.Runs.Single();
        typeof(PreviewRun).GetProperty(nameof(PreviewRun.Deployment))!.SetValue(run, run.Deployment.Replace("Standard_LRS", "Standard_ZRS", StringComparison.Ordinal));

        await setup.RunPassAsync(TestContext.CancellationToken);

        Assert.IsEmpty(setup.Preview.Calls);
        Assert.AreEqual($"{PreviewRunStatus.Failed}|{PreviewFailureCodes.BundleChanged}", $"{run.Status}|{run.FailureCode}");
    }

    [TestMethod]
    public async Task APassThatFindsTheLeaseHeldCallsNoOneAndSaysWhenToTryAgain()
    {
        var setup = new Setup();
        await setup.QueueAsync();
        setup.Leases.Hold(PreviewWorker.LeaseName, Guid.NewGuid(), At.AddMinutes(3));

        var pass = await setup.RunPassAsync(TestContext.CancellationToken);

        Assert.AreEqual($"{PreviewPassEnd.LeaseHeldElsewhere}|{At.AddMinutes(3)}", $"{pass.End}|{pass.RetryAtUtc}");
        Assert.IsEmpty(setup.Preview.Calls);
        Assert.AreEqual(PreviewRunStatus.Queued, setup.Store.Runs.Single().Status);
    }

    [TestMethod]
    public async Task ARequesterReadsOnlyTheirOwnRequestsPreviewsAndAnApproverReadsAny()
    {
        var setup = new Setup();
        await setup.QueueAsync();

        var own = await setup.ReadAsync(Requester);
        var approver = await setup.ReadAsync(Approver, AppRoles.Approver);
        var other = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.ReadAsync(OtherRequester));
        var viewer = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.ReadAsync(Requester, AppRoles.Viewer));

        Assert.AreEqual(PreviewRunStatus.Queued, own!.Status);
        Assert.AreEqual(own.PreviewRunId, approver!.PreviewRunId);
        Assert.AreEqual($"{AuthErrorCodes.Forbidden}|{AuthErrorCodes.Forbidden}", $"{other.Code}|{viewer.Code}");
    }

    // Every text the run row and its changes hold.
    private static string Stored(PreviewRun run) =>
        string.Join('|', typeof(PreviewRun).GetProperties().Where(p => p.PropertyType == typeof(string)).Select(p => p.GetValue(run)))
        + string.Join('|', run.Changes.Select(c => c.ResourceId));

    private sealed class HangingPreview(TaskCompletionSource called) : IPreviewService
    {
        public async Task<PreviewResult> PreviewAsync(Application.Deployments.PreparedDeployment deployment, CancellationToken cancellationToken)
        {
            called.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new PreviewResult([]);
        }
    }

    private sealed class Setup
    {
        public Setup()
        {
            Preview = new FakePreviewService(Store);
            var project = Project.Create(Guid.NewGuid(), DeploymentFixture.ProjectKey, "Billing");
            typeof(AuditableEntity).GetProperty(nameof(AuditableEntity.Id))!.SetValue(project, 3);
            var request = ChangeRequest.Create(Guid.NewGuid(), project, DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, DeploymentFixture.AccountName, Requester);
            typeof(AuditableEntity).GetProperty(nameof(AuditableEntity.Id))!.SetValue(request, DeploymentFixture.RequestId);
            request.AddVersion(request.Version, Guid.NewGuid(), Requester, BundleHash, [new("accountName", ParameterProvenance.Person), new("sku", ParameterProvenance.Person)], At);
            Store.Requests.Add(request);
            Runs = new PreviewRuns(Store, Store, Time);
        }

        public FakeTimeProvider Time { get; } = new(At);

        public FakePreviewStore Store { get; } = new();

        public FakePreviewService Preview { get; }

        public FakeJobLeaseStore Leases { get; } = new();

        public CountingTrigger Trigger { get; } = new();

        public PreviewRuns Runs { get; }

        public RecordingLogger<PreviewWorker> Log { get; } = new();

        public Task<int> QueueAsync(Guid? key = null, PreviewUser? user = null, Application.Deployments.DeploymentInputs? inputs = null) =>
            Service(user ?? new PreviewUser(Requester, AppRoles.Requester)).QueueAsync(
                new QueuePreviewCommand(DeploymentFixture.RequestId, 1, key ?? Guid.NewGuid()), inputs ?? DeploymentFixture.Inputs(), StackSettings.Default, CancellationToken.None);

        public Task<PreviewRunDto?> ReadAsync(int userId, string role = AppRoles.Requester) =>
            Service(new PreviewUser(userId, role)).GetLatestAsync(DeploymentFixture.RequestId, 1, CancellationToken.None);

        public Task<PreviewPassResult> RunPassAsync(CancellationToken cancellationToken) => Worker(Preview).RunAsync(TestLeases.Timing, cancellationToken);

        public PreviewWorker Worker(IPreviewService preview) =>
            new(new FakeOperationRunner(Runs, new PreviewExecution(BlueprintFiles.Gate(), preview), new JobLeases(Leases, Leases, Time)), Time, Log);

        private RequestPreviews Service(PreviewUser user)
        {
            var authorizer = new RoleAuthorizer(user);
            return new RequestPreviews(Store, Store, Store, Store, BlueprintFiles.Gate(), Trigger, authorizer, new TokenRoleGuard(authorizer), user, Time);
        }
    }
}
