using System.Collections;
using System.Collections.Frozen;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Notifications;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Verifications;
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
using Decasoft.DevOpsPlatform.UnitTests.Requests;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Previews;

// The queue command and the job's pass together, over fakes that commit like the database.
[TestClass]
public sealed partial class RequestPreviewTests
{
    private const int Requester = 7;
    private const int OtherRequester = 8;
    private const int Approver = 9;
    private const int ProjectId = 3;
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
    public async Task ARunThatCrashedAndIsOlderThanItsTimeoutReadsAsNotFinishedInterrupted()
    {
        var setup = new Setup();
        var previewRunId = await setup.QueueAsync();
        // The job took the run and its process stopped before any result.
        await setup.Runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken);

        setup.Time.Advance(PreviewRun.Timeout - TimeSpan.FromSeconds(1));
        var beforeTimeout = await setup.ReadAsync(Requester);
        setup.Time.Advance(TimeSpan.FromSeconds(1));
        var afterTimeout = await setup.ReadAsync(Requester);

        Assert.AreEqual($"{previewRunId}|{PreviewRunStatus.Running}", $"{beforeTimeout!.PreviewRunId}|{beforeTimeout.Status}");
        Assert.AreEqual(
            $"{PreviewRunStatus.NotFinished}|{PreviewNotFinishedReasons.Interrupted}|||",
            $"{afterTimeout!.Status}|{afterTimeout.FailureCode}|{afterTimeout.Counts}|{afterTimeout.HasDelete}|{afterTimeout.AzureErrorCode}");
    }

    [TestMethod]
    public async Task AQueuedRunOlderThanItsTimeoutReadsAndIsStoredAsNotStartedAndIsNeverSentToAzure()
    {
        var setup = new Setup();
        await setup.QueueAsync();

        setup.Time.Advance(PreviewRun.Timeout);
        var beforeTheClaim = await setup.ReadAsync(Requester);
        var pass = await setup.RunPassAsync(TestContext.CancellationToken);
        var read = await setup.ReadAsync(Requester);

        Assert.AreEqual(0, pass.Previewed);
        Assert.IsEmpty(setup.Preview.Calls);
        Assert.AreEqual($"{PreviewRunStatus.NotFinished}|{PreviewNotFinishedReasons.NotStarted}", $"{beforeTheClaim!.Status}|{beforeTheClaim.FailureCode}");
        Assert.AreEqual($"{PreviewRunStatus.NotFinished}|{PreviewNotFinishedReasons.NotStarted}", $"{read!.Status}|{read.FailureCode}");
        var stored = setup.Store.Runs.Single();
        Assert.AreEqual($"{PreviewRunStatus.NotFinished}|{PreviewNotFinishedReasons.NotStarted}", $"{stored.Status}|{stored.FailureCode}");
    }

    [TestMethod]
    public async Task AWhatIfStillRunningAtHalfTheLeaseIsCutOffAndRecordedAsTimedOutLongBeforeTheRunExpires()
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
        Assert.IsLessThan(run.ExpiresAtUtc, setup.Time.GetUtcNow(), "The call was cut off by the lease, not by the run's expiry.");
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
    public async Task EachRecordedResultTellsTheRequestPagesItsRequestOnlyAndAPassWithNothingToTakeTellsNothing()
    {
        var succeeded = new Setup();
        var failed = new Setup();
        var idle = new Setup();
        failed.Preview.Answer = _ => throw new PreviewFailedException(PreviewFailureCodes.AzureError, azureErrorCode: "InvalidTemplateDeployment");
        await succeeded.QueueAsync();
        await failed.QueueAsync();

        await succeeded.RunPassAsync(TestContext.CancellationToken);
        await failed.RunPassAsync(TestContext.CancellationToken);
        await idle.RunPassAsync(TestContext.CancellationToken);

        var expected = new Application.Requests.RequestEvent(Application.Requests.RequestEventKind.PreviewFinished, DeploymentFixture.RequestId, Version: null, RequesterUserId: null);
        Assert.AreEqual(expected, Assert.ContainsSingle(succeeded.Events.Published));
        Assert.AreEqual(expected, Assert.ContainsSingle(failed.Events.Published));
        Assert.IsEmpty(idle.Events.Published);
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
    public async Task AnAdminQueuesThePreviewOfAVersionTheyWrote()
    {
        var setup = new Setup();

        var previewRunId = await setup.QueueAsync(user: new PreviewUser(Requester, AppRoles.Admin));

        var run = setup.Store.Runs.Single();
        Assert.AreEqual($"{previewRunId}|{Requester}|{PreviewRunStatus.Queued}", $"{run.Id}|{run.RequestedByUserId}|{run.Status}");
        Assert.AreEqual(1, setup.Trigger.Requests);
    }

    [TestMethod]
    public async Task AnAdminStillCanNotPreviewAVersionSomeoneElseWrote()
    {
        var setup = new Setup();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.QueueAsync(user: new PreviewUser(Approver, AppRoles.Admin)));

        Assert.AreEqual(PreviewErrorCodes.NotAuthor, error.Code);
        Assert.IsEmpty(setup.Store.Runs);
    }

    [TestMethod]
    public void TheRequestPageIsToldWhyItsReaderCanNotQueueAPreview()
    {
        var withoutAdminPreviews = new Dictionary<AppAction, FrozenSet<string>>(AuthorizationTable.Rows)
        {
            [AppAction.RequestPreview] = new[] { AppRoles.Requester }.ToFrozenSet(StringComparer.Ordinal),
        };
        var admin = new RoleAuthorizer(new PreviewUser(Requester, AppRoles.Admin), withoutAdminPreviews);
        var requester = new RoleAuthorizer(new PreviewUser(Requester, AppRoles.Requester));

        Assert.AreEqual(
            $"|{PreviewErrorCodes.NotAuthor}|{PreviewErrorCodes.NotAllowedInStatus}|{PreviewErrorCodes.RoleNotAllowed}",
            string.Join('|', [
                RequestPreviews.QueueRefusal(requester, isRequester: true, ChangeRequestStatus.Draft),
                RequestPreviews.QueueRefusal(requester, isRequester: false, ChangeRequestStatus.Draft),
                RequestPreviews.QueueRefusal(requester, isRequester: true, ChangeRequestStatus.Cancelled),
                RequestPreviews.QueueRefusal(admin, isRequester: true, ChangeRequestStatus.Draft),
            ]));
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

    [TestMethod]
    public async Task ARemovedMemberCanNeitherQueueNorReadAndIsToldTheRequestDoesNotExist()
    {
        var setup = new Setup();
        await setup.QueueAsync();
        setup.Store.Members.RemoveAll(m => m.MemberObjectId == PreviewUser.ObjectIdOf(Requester));

        var read = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.ReadAsync(Requester));
        var queue = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.QueueAsync());

        Assert.AreEqual($"{PreviewErrorCodes.RequestNotFound}|{DomainErrorKind.NotFound}", $"{read.Code}|{read.Kind}");
        Assert.AreEqual($"{PreviewErrorCodes.RequestNotFound}|{DomainErrorKind.NotFound}", $"{queue.Code}|{queue.Kind}");
        Assert.AreEqual("1|1", $"{setup.Store.Runs.Count}|{setup.Store.Audit.Count}");
    }

    // The answer for a request the caller can't see is the answer for one that doesn't exist, so the id says nothing.
    [TestMethod]
    public async Task ARequestTheCallerCanNotSeeAnswersExactlyAsAMissingOne()
    {
        const int Outsider = 10;
        const int MissingRequestId = 999;
        var setup = new Setup();
        await setup.QueueAsync();
        var outsider = new PreviewUser(Outsider, AppRoles.Requester);

        var hiddenRead = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.ReadAsync(Outsider));
        var missingRead = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.ReadAsync(Outsider, changeRequestId: MissingRequestId));
        var hiddenQueue = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.QueueAsync(user: outsider));
        var missingQueue = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            setup.QueueAsync(user: outsider, inputs: DeploymentFixture.Inputs(requestId: MissingRequestId), changeRequestId: MissingRequestId));

        Assert.AreEqual($"{missingRead.Code}|{missingRead.Kind}|{missingRead.Message}", $"{hiddenRead.Code}|{hiddenRead.Kind}|{hiddenRead.Message}");
        Assert.AreEqual($"{missingQueue.Code}|{missingQueue.Kind}|{missingQueue.Message}", $"{hiddenQueue.Code}|{hiddenQueue.Kind}|{hiddenQueue.Message}");
        Assert.AreEqual(DomainErrorKind.NotFound, hiddenQueue.Kind);
        Assert.HasCount(1, setup.Store.Runs);
    }

    [TestMethod]
    [DataRow(ChangeRequestStatus.Cancelled)]
    [DataRow(ChangeRequestStatus.Run)]
    public async Task AClosedRequestIsNotPreviewed(ChangeRequestStatus closed)
    {
        var setup = new Setup();
        typeof(ChangeRequest).GetProperty(nameof(ChangeRequest.Status))!.SetValue(setup.Request, closed);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.QueueAsync());

        Assert.AreEqual($"{PreviewErrorCodes.NotAllowedInStatus}|{DomainErrorKind.Rule}", $"{error.Code}|{error.Kind}");
        Assert.IsEmpty(setup.Store.Runs);
        Assert.AreEqual(0, setup.Trigger.Requests);
    }

    [TestMethod]
    public async Task InputsForAGroupTheEnvironmentNoLongerHasAreRefusedEvenWhenTheyAreTheVersions()
    {
        var setup = new Setup();
        setup.Environment.Change(
            setup.Environment.Version, DeploymentFixture.EnvironmentName, DeploymentFixture.Subscription, "rg-billing-moved", EnvironmentKind.Dev, isProduction: false, hasOpenChangeRequests: false);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.QueueAsync());

        Assert.AreEqual(PreviewErrorCodes.EnvironmentMismatch, error.Code);
        Assert.IsEmpty(setup.Store.Runs);
    }

    // Each version below was built from the inputs it is queued with, so only the request's own environment and stack refuse them.
    [TestMethod]
    public async Task InputsForAnotherEnvironmentOrStackThanTheRequestsAreRefused()
    {
        var setup = new Setup();
        var otherEnvironment = DeploymentFixture.Inputs(requestId: 50, environmentId: 8);
        var otherSubscription = DeploymentFixture.Inputs(requestId: 51, scope: Application.Azure.ResourceGroupScope.Create(Guid.Parse("99999999-9999-9999-9999-999999999999"), "rg-billing-dev"));
        var otherInstance = DeploymentFixture.Inputs(DeploymentFixture.Values(accountName: "stbilling02"), requestId: 52);
        setup.AddRequest(50, otherEnvironment);
        setup.AddRequest(51, otherSubscription);
        setup.AddRequest(52, otherInstance);

        var codes = new List<string>();
        foreach (var (requestId, inputs) in new[] { (50, otherEnvironment), (51, otherSubscription), (52, otherInstance) })
        {
            codes.Add((await Assert.ThrowsExactlyAsync<DomainException>(() => setup.QueueAsync(inputs: inputs, changeRequestId: requestId))).Code);
        }

        CollectionAssert.AreEqual(Enumerable.Repeat(PreviewErrorCodes.EnvironmentMismatch, 3).ToArray(), codes);
        Assert.IsEmpty(setup.Store.Runs);
    }

    // Each version below hashes exactly the inputs and settings it is queued with: only the deploy rule refuses them.
    [TestMethod]
    [DataRow(ActionOnUnmanage.DeleteResources)]
    [DataRow(ActionOnUnmanage.DeleteAll)]
    public async Task AVersionInAnUnmanageModeThatDeletesIsNotPreviewed(ActionOnUnmanage mode)
    {
        var setup = new Setup();
        var settings = new StackSettings(mode, DenySettingsMode.None);
        var inputs = DeploymentFixture.Inputs(requestId: 50);
        setup.AddRequest(50, inputs, settings: settings);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.QueueAsync(inputs: inputs, changeRequestId: 50, settings: settings));

        Assert.AreEqual($"{DeploymentErrorCodes.UnmanageModeNotPreviewable}|{DomainErrorKind.Rule}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual("0|0|0", $"{setup.Store.Runs.Count}|{setup.Store.Audit.Count}|{setup.Trigger.Requests}");
    }

    [TestMethod]
    [DataRow("rg-billing(dev)")]
    [DataRow("-rg-billing")]
    public async Task AVersionForAGroupNoScriptCanNameWholeIsNotPreviewed(string resourceGroup)
    {
        var setup = new Setup();
        setup.Environment.Change(
            setup.Environment.Version, DeploymentFixture.EnvironmentName, DeploymentFixture.Subscription, resourceGroup, EnvironmentKind.Dev, isProduction: false, hasOpenChangeRequests: false);
        var inputs = DeploymentFixture.Inputs(requestId: 50, scope: Application.Azure.ResourceGroupScope.Create(DeploymentFixture.Subscription, resourceGroup));
        setup.AddRequest(50, inputs);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.QueueAsync(inputs: inputs, changeRequestId: 50));

        Assert.AreEqual($"{DeploymentErrorCodes.ResourceGroupNotScriptSafe}|{DomainErrorKind.Rule}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual("0|0", $"{setup.Store.Runs.Count}|{setup.Store.Audit.Count}");
    }

    // Incremental what-if names every other resource of the group as Ignore; a requester would read the whole group.
    [TestMethod]
    public async Task IgnoredResourcesAreCountedButTheirIdsAreNeverStored()
    {
        var setup = new Setup();
        setup.Preview.Answer = _ => new PreviewResult(
        [
            new PredictedChange("/subscriptions/x/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/stbilling01", PredictedChangeKind.Create, null),
            new PredictedChange("/subscriptions/x/resourceGroups/rg/providers/Microsoft.KeyVault/vaults/kv-payroll", PredictedChangeKind.Ignore, null),
            new PredictedChange("/subscriptions/x/resourceGroups/rg/providers/Microsoft.Sql/servers/sql-hr", PredictedChangeKind.Ignore, null),
        ]);
        await setup.QueueAsync();

        await setup.RunPassAsync(TestContext.CancellationToken);
        var read = await setup.ReadAsync(Requester);

        Assert.AreEqual($"{PreviewRunStatus.Succeeded}|1|2|0", $"{read!.Status}|{read.Counts!.Create}|{read.Counts.Ignore}|{read.ChangesOmitted}");
        Assert.AreEqual("Create", string.Join(';', read.Changes.Select(c => c.Kind)));
        Assert.IsFalse(Stored(setup.Store.Runs.Single()).Contains("payroll", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task QueueingAVersionWhoseRunIsStillOpenReturnsThatRun()
    {
        var setup = new Setup();

        var first = await setup.QueueAsync();
        var whileQueued = await setup.QueueAsync();
        await setup.Runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken);
        var whileRunning = await setup.QueueAsync();
        setup.Time.Advance(PreviewRun.Timeout);
        var afterExpiry = await setup.QueueAsync();

        Assert.AreEqual($"{first}|{first}", $"{whileQueued}|{whileRunning}");
        Assert.AreNotEqual(first, afterExpiry, "A run that reads as not finished is no longer open.");
        Assert.AreEqual("2|2", $"{setup.Store.Runs.Count}|{setup.Store.Audit.Count}");
    }

    // A run whose queueing process stopped before the job's pass waits for nobody else.
    [TestMethod]
    public async Task QueueingAVersionWhoseRunIsStillOpenWakesTheJob()
    {
        var setup = new Setup();
        await setup.QueueAsync();

        await setup.QueueAsync();

        Assert.AreEqual(2, setup.Trigger.Requests);
    }

    [TestMethod]
    public async Task AnExpiredOpenRunIsFinishedAsNotStartedWhenItsVersionIsQueuedAgain()
    {
        var setup = new Setup();
        var expired = await setup.QueueAsync();
        setup.Time.Advance(PreviewRun.Timeout);

        var again = await setup.QueueAsync();

        Assert.AreEqual(
            $"{expired} {PreviewRunStatus.NotFinished} {PreviewNotFinishedReasons.NotStarted};{again} {PreviewRunStatus.Queued} ",
            string.Join(';', setup.Store.Runs.Select(r => $"{r.Id} {r.Status} {r.FailureCode}")));
    }

    [TestMethod]
    public async Task AQueueThatLosesTheRaceForItsVersionAnswersWithTheWinnersRunAndWakesTheJob()
    {
        var setup = new Setup();
        var winner = 0;
        setup.Store.BeforeNextRunInsert = () => winner = setup.Store.AddCommitted(
            PreviewRun.Queue(Guid.NewGuid(), DeploymentFixture.RequestId, 1, BundleHash, Requester, "{}", At));

        var previewRunId = await setup.QueueAsync();

        Assert.AreEqual(winner, previewRunId);
        Assert.AreEqual("1|0|1", $"{setup.Store.Runs.Count}|{setup.Store.Audit.Count}|{setup.Trigger.Requests}");
    }

    [TestMethod]
    public async Task APersonWithTooManyOpenPreviewsIsRefusedAnother()
    {
        var setup = new Setup();
        var requests = Enumerable.Range(60, PreviewRun.MaxOpenPerUser).ToList();
        foreach (var requestId in requests)
        {
            var inputs = DeploymentFixture.Inputs(DeploymentFixture.Values(accountName: $"stbilling{requestId}"), requestId: requestId);
            setup.AddRequest(requestId, inputs, instanceName: $"stbilling{requestId}");
            await setup.QueueAsync(inputs: inputs, changeRequestId: requestId);
        }

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.QueueAsync());
        setup.Time.Advance(PreviewRun.Timeout);
        var afterExpiry = await setup.QueueAsync();

        Assert.AreEqual($"{PreviewErrorCodes.TooManyOpen}|{DomainErrorKind.Rule}", $"{error.Code}|{error.Kind}");
        Assert.HasCount(PreviewRun.MaxOpenPerUser + 1, setup.Store.Runs, "Runs that expired no longer count.");
        Assert.AreEqual(afterExpiry, setup.Store.Runs[^1].Id);
    }

    [TestMethod]
    public async Task ACreationKeyAlreadyUsedForAnotherRequestIsRefusedNotAnsweredWithThatRun()
    {
        var setup = new Setup();
        var inputs = DeploymentFixture.Inputs(DeploymentFixture.Values(accountName: "stbilling02"), requestId: 50);
        setup.AddRequest(50, inputs, instanceName: "stbilling02");
        var key = Guid.NewGuid();
        await setup.QueueAsync(key);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.QueueAsync(key, inputs: inputs, changeRequestId: 50));

        Assert.AreEqual($"{PreviewErrorCodes.CreationKeyInUse}|{DomainErrorKind.Conflict}", $"{error.Code}|{error.Kind}");
        Assert.HasCount(1, setup.Store.Runs);
    }

    // The hash is taken from the copy the job will read back, so what is stored is what was checked.
    [TestMethod]
    public async Task TheStoredDeploymentIsTheCopyThatWasHashedAndScanned()
    {
        var setup = new Setup();
        var shifting = DeploymentFixture.Inputs(new ChangesAfterFirstRead(DeploymentFixture.Values(), "sku", "Standard_ZRS"));

        await setup.QueueAsync(inputs: shifting);

        var run = setup.Store.Runs.Single();
        var (stored, settings) = PreviewDeployment.Read(run.Deployment);
        Assert.AreEqual(run.BundleHash, ApprovalBundle.Create(PreparedDeployment.Prepare(BlueprintFiles.Gate(), stored), settings, DeploymentScriptGenerator.Version).Sha256);
    }

    [TestMethod]
    public async Task AClaimWhoseCommitFailsLeavesTheRunQueuedForTheNextPass()
    {
        var setup = new Setup();
        await setup.QueueAsync();
        setup.Store.FailNextCommit = true;

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => setup.Runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken));
        var pass = await setup.RunPassAsync(TestContext.CancellationToken);

        Assert.AreEqual(1, pass.Previewed, "The run was still queued after the failed commit.");
        Assert.AreEqual(PreviewRunStatus.Succeeded, setup.Store.Runs.Single().Status);
    }

    [TestMethod]
    public async Task AResultThatCanNotBeRecordedAfterAzureAnsweredIsNotLoggedAsARefusalBeforeAzure()
    {
        var setup = new Setup();
        // Another writer changed the run while Azure answered, so recording the result meets a version conflict.
        setup.Preview.Answer = _ =>
        {
            var run = setup.Store.Runs.Single();
            typeof(PreviewRun).GetProperty(nameof(PreviewRun.Version))!.SetValue(run, run.Version + 1);
            return new PreviewResult([]);
        };
        await setup.QueueAsync();

        await setup.RunPassAsync(TestContext.CancellationToken);

        var templates = setup.Log.Entries.Select(entry => $"{entry.State.FirstOrDefault(pair => pair.Key == "{OriginalFormat}").Value}").ToList();
        Assert.HasCount(1, setup.Preview.Calls);
        Assert.IsFalse(templates.Any(t => t.Contains("before any Azure call", StringComparison.Ordinal)), string.Join(" / ", templates));
        Assert.IsTrue(templates.Any(t => t.Contains("after Azure answered", StringComparison.Ordinal)), string.Join(" / ", templates));
    }

    // Every text the run row and its changes hold.
    private static string Stored(PreviewRun run) =>
        string.Join('|', typeof(PreviewRun).GetProperties().Where(p => p.PropertyType == typeof(string)).Select(p => p.GetValue(run)))
        + string.Join('|', run.Changes.Select(c => c.ResourceId));

    // A caller's values that read differently after the first time, so two reads of the inputs can disagree.
    private sealed class ChangesAfterFirstRead(IReadOnlyDictionary<string, string?> first, string field, string later) : IReadOnlyDictionary<string, string?>
    {
        private int _reads;

        public int Count => first.Count;

        public IEnumerable<string> Keys => first.Keys;

        public IEnumerable<string?> Values => Current().Values;

        public string? this[string key] => Current()[key];

        public bool ContainsKey(string key) => first.ContainsKey(key);

        public bool TryGetValue(string key, out string? value) => Current().TryGetValue(key, out value);

        public IEnumerator<KeyValuePair<string, string?>> GetEnumerator() => Current().GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private IReadOnlyDictionary<string, string?> Current() =>
            Interlocked.Increment(ref _reads) == 1 ? first : new Dictionary<string, string?>(first) { [field] = later };
    }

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
            Project = Project.Create(Guid.NewGuid(), DeploymentFixture.ProjectKey, "Billing");
            SetId(Project, ProjectId);
            Environment = Project.AddEnvironment(
                Project.Version, Guid.NewGuid(), DeploymentFixture.EnvironmentName, DeploymentFixture.Subscription, DeploymentFixture.Scope.ResourceGroupName, EnvironmentKind.Dev, isProduction: false);
            SetId(Environment, DeploymentFixture.EnvironmentId);
            Store.Environments.Add(Environment);
            Store.Members.Add((ProjectId, PreviewUser.ObjectIdOf(Requester)));
            Store.Members.Add((ProjectId, PreviewUser.ObjectIdOf(OtherRequester)));
            Request = AddRequest(DeploymentFixture.RequestId, DeploymentFixture.Inputs());
            Runs = new PreviewRuns(Store, Store, new RequestNotifications(Store, new Requests.SignedInUsers(), Time, NullLogger<RequestNotifications>.Instance), Events, Time);
        }

        public Project Project { get; }

        public ProjectEnvironment Environment { get; }

        public ChangeRequest Request { get; }

        public FakeTimeProvider Time { get; } = new(At);

        public FakePreviewStore Store { get; } = new();

        public FakePreviewService Preview { get; }

        public FakeJobLeaseStore Leases { get; } = new();

        public CountingTrigger Trigger { get; } = new();

        public PreviewRuns Runs { get; }

        public RecordingLogger<PreviewWorker> Log { get; } = new();

        public RecordingRequestEvents Events { get; } = new();

        /// <param name="versionInputs">What the request's one version was built from; the request itself is always for environment 7.</param>
        public ChangeRequest AddRequest(
            int requestId, DeploymentInputs versionInputs, string instanceName = DeploymentFixture.AccountName, StackSettings? settings = null, int requester = Requester)
        {
            var request = ChangeRequest.Create(Guid.NewGuid(), Project, DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, instanceName, requester);
            SetId(request, requestId);
            var bundleHash = ApprovalBundle.Create(PreparedDeployment.Prepare(BlueprintFiles.Gate(), versionInputs), settings ?? StackSettings.Default, DeploymentScriptGenerator.Version).Sha256;
            request.AddVersion(request.Version, Guid.NewGuid(), requester, bundleHash, [new("accountName", ParameterProvenance.Person), new("sku", ParameterProvenance.Person)], At);
            Store.Requests.Add(request);
            return request;
        }

        public Task<int> QueueAsync(Guid? key = null, PreviewUser? user = null, DeploymentInputs? inputs = null, int changeRequestId = DeploymentFixture.RequestId, StackSettings? settings = null) =>
            Service(user ?? new PreviewUser(Requester, AppRoles.Requester)).QueueAsync(
                new QueuePreviewCommand(changeRequestId, 1, key ?? Guid.NewGuid()), inputs ?? DeploymentFixture.Inputs(), settings ?? StackSettings.Default, CancellationToken.None);

        public Task<PreviewRunDto?> ReadAsync(int userId, string role = AppRoles.Requester, int changeRequestId = DeploymentFixture.RequestId) =>
            Service(new PreviewUser(userId, role)).GetLatestAsync(changeRequestId, 1, CancellationToken.None);

        public Task<IReadOnlyList<RequestPreviewStatusDto>> ListLatestOfMineAsync(int userId, string role, params int[] changeRequestIds) =>
            Service(new PreviewUser(userId, role)).ListLatestOfMineAsync(changeRequestIds, CancellationToken.None);

        public Task<PreviewPassResult> RunPassAsync(CancellationToken cancellationToken) => Worker(Preview).RunAsync(TestLeases.Timing, cancellationToken);

        public PreviewWorker Worker(IPreviewService preview) =>
            Worker(new FakeOperationRunner(
                Runs, new PreviewExecution(BlueprintFiles.Gate(), preview, new FakeVerificationReader()), new VerificationRuns(new NoVerifications(), Store, Store, Events, Time), new JobLeases(Leases, Leases, Time),
                new PlatformRunJobRuns(new NoPlatformRuns(), Store, Store, Events, Time)));

        private PreviewWorker Worker(FakeOperationRunner runner) =>
            new(runner, Events, new VerificationWorker(runner, Time, NullLogger<VerificationWorker>.Instance), new PlatformRunWorker(runner, Time, NullLogger<PlatformRunWorker>.Instance), Time, Log);

        private RequestPreviews Service(PreviewUser user)
        {
            var authorizer = new RoleAuthorizer(user);
            return new RequestPreviews(Store, Store, Store, Store, Store, BlueprintFiles.Gate(), Trigger, authorizer, new TokenRoleGuard(user), new VisibleScopeResolver(user), user, new RequestNotifications(Store, new Requests.SignedInUsers(), Time, NullLogger<RequestNotifications>.Instance), Events, Time);
        }

        private static void SetId(object entity, int id) => typeof(AuditableEntity).GetProperty(nameof(AuditableEntity.Id))!.SetValue(entity, id);
    }
}
