using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Notifications;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Application.Verifications;
using Decasoft.DevOpsPlatform.Application.Jobs;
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
using Decasoft.DevOpsPlatform.UnitTests.Previews;
using Decasoft.DevOpsPlatform.UnitTests.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

// The request services over a fake store that commits and rolls back like the database.
[TestClass]
public sealed partial class ChangeRequestServiceTests
{
    private const int Requester = 7;
    private const int OtherMember = 8;
    private const int Approver = 9;
    private const int SecondApprover = 10;
    private const int Outsider = 11;
    private const int ProjectId = 3;

    private static readonly DateTimeOffset At = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
    private static readonly EntraApplication EntraApp = new(Guid.Parse("5a1f0c3e-7b2d-4e8f-9a6c-1d2e3f4a5b6c"), Guid.Parse("66666666-7777-8888-9999-aaaaaaaaaaaa"));

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task ARequesterWhoAlsoHoldsApproverIsRefusedOnTheirOwnRequestWithAStableCode()
    {
        var setup = new Setup();
        var requester = new RequestUser(Requester, AppRoles.Requester, AppRoles.Approver);
        var requestId = await setup.SubmittedAsync(requester);
        var auditBefore = setup.Store.Audit.Count;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.ApproveAsync(requestId, requester));

        Assert.AreEqual($"{ChangeRequestErrorCodes.ApproverIsRequester}|{DomainErrorKind.Forbidden}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual($"Submitted|0|{auditBefore}", $"{setup.Request(requestId).Status}|{setup.Request(requestId).Decisions.Count}|{setup.Store.Audit.Count}");
    }

    [TestMethod]
    public async Task AStaleBundleHashIsRefusedWithConflict()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();
        var request = setup.Request(requestId);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            setup.Approvals(new RequestUser(Approver, AppRoles.Approver)).ApproveAsync(new(Guid.NewGuid(), requestId, request.Version, new string('e', 64)), CancellationToken.None));

        Assert.AreEqual($"{ChangeRequestErrorCodes.BundleChanged}|{DomainErrorKind.Conflict}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual(ChangeRequestStatus.Submitted, request.Status);
    }

    [TestMethod]
    public async Task AStaleVersionIsRefusedWithConflict()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();
        var request = setup.Request(requestId);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            setup.Approvals(new RequestUser(Approver, AppRoles.Approver)).ApproveAsync(new(Guid.NewGuid(), requestId, request.Version - 1, request.LatestBundleHash!), CancellationToken.None));

        Assert.AreEqual($"{ChangeRequestErrorCodes.VersionConflict}|{DomainErrorKind.Conflict}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual(ChangeRequestStatus.Submitted, request.Status);
    }

    [TestMethod]
    public async Task EveryCommandRepeatedWithItsKeyDoesNothingTheSecondTime()
    {
        var setup = new Setup();
        var drafts = setup.Drafts(new RequestUser(Requester, AppRoles.Requester));
        var create = new CreateChangeRequestCommand(Guid.NewGuid(), DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, DeploymentFixture.AccountName);

        var requestId = await drafts.CreateAsync(create, CancellationToken.None);
        var again = await drafts.CreateAsync(create, CancellationToken.None);
        var addVersion = new AddRequestVersionCommand(Guid.NewGuid(), requestId, setup.Request(requestId).Version);
        var number = await drafts.AddVersionAsync(addVersion, Setup.Inputs(requestId), StackSettings.Default, CancellationToken.None);
        var numberAgain = await drafts.AddVersionAsync(addVersion, Setup.Inputs(requestId), StackSettings.Default, CancellationToken.None);
        setup.SucceededPreview(requestId);
        var submit = new ChangeRequestStepCommand(Guid.NewGuid(), requestId, setup.Request(requestId).Version);
        await drafts.SubmitAsync(submit, CancellationToken.None);
        await drafts.SubmitAsync(submit, CancellationToken.None);
        var approve = new DecideRequestCommand(Guid.NewGuid(), requestId, setup.Request(requestId).Version, setup.Request(requestId).LatestBundleHash!);
        var approvals = setup.Approvals(new RequestUser(Approver, AppRoles.Approver));
        await approvals.ApproveAsync(approve, CancellationToken.None);
        await approvals.ApproveAsync(approve, CancellationToken.None);
        var cancel = new ChangeRequestStepCommand(Guid.NewGuid(), requestId, setup.Request(requestId).Version);
        await drafts.CancelAsync(cancel, CancellationToken.None);
        await drafts.CancelAsync(cancel, CancellationToken.None);

        var request = setup.Request(requestId);
        Assert.AreEqual($"{requestId}|1|1", $"{again}|{number}|{numberAgain}");
        Assert.AreEqual("1|Cancelled|1|1|4", $"{setup.Store.Requests.Count}|{request.Status}|{request.VersionCount}|{request.Decisions.Count}|{request.Version}");
        Assert.AreEqual(
            string.Join(';', AuditEntry.ChangeRequestCreated, AuditEntry.ChangeRequestVersionAdded, AuditEntry.ChangeRequestSubmitted, AuditEntry.ChangeRequestApproved, AuditEntry.ChangeRequestCancelled),
            string.Join(';', setup.Store.Audit.Select(a => a.Action)));
    }

    [TestMethod]
    public async Task EachChangeWritesOneAuditEntryWithTheCommandKeyAndTheActor()
    {
        var setup = new Setup();
        var keys = new List<Guid>();
        var drafts = setup.Drafts(new RequestUser(Requester, AppRoles.Requester));

        keys.Add(Guid.NewGuid());
        var requestId = await drafts.CreateAsync(new(keys[^1], DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, DeploymentFixture.AccountName), CancellationToken.None);
        keys.Add(Guid.NewGuid());
        await drafts.AddVersionAsync(new(keys[^1], requestId, setup.Request(requestId).Version), Setup.Inputs(requestId), StackSettings.Default, CancellationToken.None);
        setup.SucceededPreview(requestId);
        keys.Add(Guid.NewGuid());
        await drafts.SubmitAsync(new(keys[^1], requestId, setup.Request(requestId).Version), CancellationToken.None);
        keys.Add(Guid.NewGuid());
        await setup.Approvals(new RequestUser(Approver, AppRoles.Approver))
            .RejectAsync(new(keys[^1], requestId, setup.Request(requestId).Version, setup.Request(requestId).LatestBundleHash!, "Use Standard_ZRS."), CancellationToken.None);

        var hash = setup.Request(requestId).LatestBundleHash;
        Assert.AreEqual(
            $"{AuditEntry.ChangeRequestCreated}|{Requester}|{requestId}||;"
            + $"{AuditEntry.ChangeRequestVersionAdded}|{Requester}|{requestId}|1|{hash};"
            + $"{AuditEntry.ChangeRequestSubmitted}|{Requester}|{requestId}|1|{hash};"
            + $"{AuditEntry.ChangeRequestRejected}|{Approver}|{requestId}|1|{hash}",
            string.Join(';', setup.Store.Audit.Select(a => $"{a.Action}|{a.ActorUserId}|{a.ChangeRequestId}|{a.ChangeRequestVersion}|{a.BundleHash}")));
        CollectionAssert.AreEqual(keys, setup.Store.Audit.Select(a => a.CreationKey).ToList());
        Assert.AreEqual(4, setup.Store.Commits, "One transaction per command.");
    }

    [TestMethod]
    public async Task AViewerAndANonMemberGetNotFound()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();
        var viewer = new RequestUser(Requester, AppRoles.Viewer);
        var outsider = new RequestUser(Outsider, AppRoles.Requester);

        var codes = new[]
        {
            await CodeAsync(() => setup.Drafts(viewer).GetAsync(requestId, CancellationToken.None)),
            await CodeAsync(() => setup.Drafts(outsider).GetAsync(requestId, CancellationToken.None)),
            await CodeAsync(() => setup.Drafts(outsider).SubmitAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None)),
            await CodeAsync(() => setup.Drafts(outsider).CancelAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None)),
            await CodeAsync(() => setup.Drafts(outsider).AddVersionAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), Setup.Inputs(requestId), StackSettings.Default, CancellationToken.None)),
        };
        var create = await CodeAsync(() => setup.Drafts(outsider).CreateAsync(
            new(Guid.NewGuid(), DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, "stother01"), CancellationToken.None));
        var mine = await setup.Drafts(viewer).ListMineAsync(CancellationToken.None);

        Assert.IsTrue(codes.All(code => code == ChangeRequestErrorCodes.NotFound), string.Join(", ", codes));
        Assert.AreEqual(ChangeRequestErrorCodes.EnvironmentNotFound, create);
        Assert.IsEmpty(mine.Requests, "The Viewer made this request in another role; as a Viewer it sees none.");
        Assert.AreEqual("Submitted|1", $"{setup.Request(requestId).Status}|{setup.Store.Requests.Count}");
    }

    [TestMethod]
    public async Task AMemberWhoDidNotMakeTheRequestSeesItButCanNotChangeIt()
    {
        var setup = new Setup();
        var requestId = await setup.DraftWithVersionAsync();
        var other = setup.Drafts(new RequestUser(OtherMember, AppRoles.Requester));

        var detail = await other.GetAsync(requestId, CancellationToken.None);
        var submit = await Assert.ThrowsExactlyAsync<DomainException>(() => other.SubmitAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None));
        var cancel = await CodeAsync(() => other.CancelAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None));

        Assert.AreEqual(requestId, detail.Summary.ChangeRequestId);
        Assert.AreEqual($"{ChangeRequestErrorCodes.NotRequester}|{DomainErrorKind.Forbidden}", $"{submit.Code}|{submit.Kind}");
        Assert.AreEqual(ChangeRequestErrorCodes.NotRequester, cancel);
        Assert.AreEqual(ChangeRequestStatus.Draft, setup.Request(requestId).Status);
    }

    [TestMethod]
    public async Task AProductionRequestNeedsTwoApprovalsFromTwoDifferentApproversWhoDidNotRequestIt()
    {
        var setup = new Setup(isProduction: true);
        var requester = new RequestUser(Requester, AppRoles.Requester, AppRoles.Approver);
        var requestId = await setup.SubmittedAsync(requester);

        await setup.ApproveAsync(requestId, new RequestUser(Approver, AppRoles.Approver));
        var afterFirst = await setup.Drafts(requester).GetAsync(requestId, CancellationToken.None);
        var sameApprover = await CodeAsync(() => setup.ApproveAsync(requestId, new RequestUser(Approver, AppRoles.Approver)));
        var byRequester = await CodeAsync(() => setup.ApproveAsync(requestId, requester));
        await setup.ApproveAsync(requestId, new RequestUser(SecondApprover, AppRoles.BackupApprover));
        var detail = await setup.Drafts(requester).GetAsync(requestId, CancellationToken.None);

        Assert.AreEqual("Submitted|True", $"{afterFirst.Summary.Status}|{afterFirst.Summary.AwaitingSecondApproval}");
        Assert.AreEqual($"{ChangeRequestErrorCodes.ApproverAlreadyDecided}|{ChangeRequestErrorCodes.ApproverIsRequester}", $"{sameApprover}|{byRequester}");
        Assert.AreEqual("Approved|False", $"{detail.Summary.Status}|{detail.Summary.AwaitingSecondApproval}");
        Assert.AreEqual(
            $"{Approver}|True|{detail.Versions[0].BundleHash};{SecondApprover}|True|{detail.Versions[0].BundleHash}",
            string.Join(';', detail.Decisions.Select(d => $"{d.ApproverUserId}|{d.ProductionRuleApplied}|{d.BundleHash}")));
        Assert.AreEqual(2, setup.Store.Audit.Count(a => a.Action == AuditEntry.ChangeRequestApproved));
    }

    // Otherwise a request approved once outside production would stay approved, on that one approval, in production.
    [TestMethod]
    public async Task AnEnvironmentWhoseRequestWasApprovedOnceOutsideProductionCanNotBeMadeProduction()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();
        await setup.ApproveAsync(requestId, new RequestUser(Approver, AppRoles.Approver));
        var environment = setup.Environment;
        var open = await setup.Store.AnyOpenInEnvironmentAsync(environment.Id, CancellationToken.None);

        var error = Assert.ThrowsExactly<DomainException>(() =>
            environment.Change(environment.Version, environment.Name, environment.SubscriptionId, environment.ResourceGroup, environment.Kind, isProduction: true, open));

        Assert.AreEqual($"{ProjectErrorCodes.EnvironmentHasOpenChangeRequests}|{DomainErrorKind.Rule}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual("Approved|False|1", $"{setup.Request(requestId).Status}|{environment.IsProduction}|{setup.Request(requestId).Decisions.Count}");
    }

    [TestMethod]
    public async Task OutsideProductionOneApprovalApproves()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();

        await setup.ApproveAsync(requestId, new RequestUser(Approver, AppRoles.Approver));

        Assert.AreEqual("Approved|False", $"{setup.Request(requestId).Status}|{setup.Request(requestId).Decisions.Single().ProductionRuleApplied}");
    }

    [TestMethod]
    public async Task SubmittingNeedsASucceededPreviewOfTheCurrentVersion()
    {
        var setup = new Setup();
        var requestId = await setup.DraftWithVersionAsync();
        var drafts = setup.Drafts(new RequestUser(Requester, AppRoles.Requester));
        Task Submit() => drafts.SubmitAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None);

        var none = await CodeAsync(Submit);
        setup.FailedPreview(requestId);
        var failed = await CodeAsync(Submit);
        setup.QueuedPreview(requestId);
        var queued = await CodeAsync(Submit);
        setup.SucceededPreview(requestId);
        await Submit();

        Assert.AreEqual(
            $"{ChangeRequestErrorCodes.PreviewRequired}|{ChangeRequestErrorCodes.PreviewRequired}|{ChangeRequestErrorCodes.PreviewRequired}",
            $"{none}|{failed}|{queued}");
        Assert.AreEqual(ChangeRequestStatus.Submitted, setup.Request(requestId).Status);
        Assert.AreEqual(1, setup.Store.Audit.Count(a => a.Action == AuditEntry.ChangeRequestSubmitted), "The refused submissions wrote nothing.");
    }

    [TestMethod]
    public async Task APreviewThatDidNotFinishCountsAsNoPreviewForSubmitting()
    {
        var setup = new Setup();
        var requestId = await setup.DraftWithVersionAsync();
        setup.NotFinishedPreview(requestId);

        var error = await CodeAsync(() => setup.Drafts(new RequestUser(Requester, AppRoles.Requester))
            .SubmitAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None));

        Assert.AreEqual($"{ChangeRequestErrorCodes.PreviewRequired}|{PreviewRunStatus.NotFinished}", $"{error}|{setup.Store.Runs.Single().Status}");
        Assert.AreEqual(ChangeRequestStatus.Draft, setup.Request(requestId).Status);
    }

    [TestMethod]
    public async Task APreviewOfAnEarlierVersionDoesNotLetTheNewOneBeSubmitted()
    {
        var setup = new Setup();
        var requestId = await setup.DraftWithVersionAsync();
        setup.SucceededPreview(requestId);
        var drafts = setup.Drafts(new RequestUser(Requester, AppRoles.Requester));
        await drafts.AddVersionAsync(
            new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), Setup.Inputs(requestId, sku: "Standard_ZRS"), StackSettings.Default, CancellationToken.None);

        var error = await CodeAsync(() => drafts.SubmitAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.PreviewRequired, error);
        Assert.AreEqual("Draft|2", $"{setup.Request(requestId).Status}|{setup.Request(requestId).VersionCount}");
    }

    [TestMethod]
    public async Task AnApprovalIsRefusedWhenTheScriptsChangedSinceTheVersionWasHashed()
    {
        var setup = new Setup();
        var requestId = await setup.CreatedAsync();
        var request = setup.Request(requestId);
        var inputs = Setup.Inputs(requestId);
        var olderScripts = ApprovalBundle.Create(PreparedDeployment.Prepare(BlueprintFiles.Gate(), inputs), StackSettings.Default, DeploymentScriptGenerator.Version - 1).Sha256;
        request.AddVersion(request.Version, Guid.NewGuid(), Requester, olderScripts, [new("accountName", ParameterProvenance.Person), new("sku", ParameterProvenance.Person)], At);
        setup.SucceededPreview(requestId, olderScripts);
        await setup.Drafts(new RequestUser(Requester, AppRoles.Requester)).SubmitAsync(new(Guid.NewGuid(), requestId, request.Version), CancellationToken.None);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.ApproveAsync(requestId, new RequestUser(Approver, AppRoles.Approver)));

        Assert.AreEqual($"{ChangeRequestErrorCodes.ScriptsChanged}|{DomainErrorKind.Conflict}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual("Submitted|0", $"{request.Status}|{request.Decisions.Count}", "The refused approval was rolled back.");
        Assert.AreEqual(0, setup.Store.Audit.Count(a => a.Action == AuditEntry.ChangeRequestApproved));
    }

    [TestMethod]
    public async Task AVersionIsHashedByThePlatformWithTheScriptGeneratorVersionAndNamesItsParameters()
    {
        var setup = new Setup();
        var requestId = await setup.CreatedAsync();

        await setup.Drafts(new RequestUser(Requester, AppRoles.Requester))
            .AddVersionAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), Setup.Inputs(requestId), StackSettings.Default, CancellationToken.None);

        var version = setup.Request(requestId).Versions.Single();
        var expected = ApprovalBundle.Create(PreparedDeployment.Prepare(BlueprintFiles.Gate(), Setup.Inputs(requestId)), StackSettings.Default, DeploymentScriptGenerator.Version).Sha256;
        Assert.AreEqual($"{expected}|{Requester}", $"{version.BundleHash}|{version.AuthorUserId}");
        Assert.AreEqual("accountName:Person;sku:Person", string.Join(';', version.Parameters.OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => $"{p.Name}:{p.Provenance}")));
    }

    [TestMethod]
    [DataRow("stack", DisplayName = "Another stack")]
    [DataRow("environment", DisplayName = "Another environment")]
    [DataRow("group", DisplayName = "Another resource group")]
    [DataRow("request", DisplayName = "Another request")]
    public async Task AVersionMustBeForTheRequestsOwnStackEnvironmentAndGroup(string other)
    {
        var setup = new Setup();
        var requestId = await setup.CreatedAsync();
        var inputs = other switch
        {
            "stack" => Setup.Inputs(requestId, accountName: "stother01"),
            "environment" => DeploymentFixture.Inputs(requestId: requestId, environmentId: DeploymentFixture.EnvironmentId + 1),
            "group" => DeploymentFixture.Inputs(requestId: requestId, scope: ResourceGroupScope.Create(DeploymentFixture.Subscription, "rg-billing-test")),
            _ => Setup.Inputs(requestId + 1),
        };

        var error = await CodeAsync(() => setup.Drafts(new RequestUser(Requester, AppRoles.Requester))
            .AddVersionAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), inputs, StackSettings.Default, CancellationToken.None));

        Assert.AreEqual(other == "request" ? ChangeRequestErrorCodes.ReferenceInvalid : ChangeRequestErrorCodes.DeploymentMismatch, error);
        Assert.AreEqual(0, setup.Request(requestId).VersionCount);
    }

    [TestMethod]
    public async Task ASecondOpenRequestOnTheSameStackIsRefusedUntilTheFirstCloses()
    {
        var setup = new Setup();
        var drafts = setup.Drafts(new RequestUser(Requester, AppRoles.Requester));
        var firstId = await setup.CreatedAsync();
        CreateChangeRequestCommand Second() => new(Guid.NewGuid(), DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, DeploymentFixture.AccountName.ToUpperInvariant());

        var busy = await Assert.ThrowsExactlyAsync<DomainException>(() => drafts.CreateAsync(Second(), CancellationToken.None));
        await drafts.CancelAsync(new(Guid.NewGuid(), firstId, setup.Request(firstId).Version), CancellationToken.None);
        var secondId = await drafts.CreateAsync(Second(), CancellationToken.None);

        Assert.AreEqual($"{ChangeRequestErrorCodes.StackHasOpenRequest}|{DomainErrorKind.Conflict}", $"{busy.Code}|{busy.Kind}");
        Assert.AreNotEqual(firstId, secondId);
    }

    [TestMethod]
    public async Task CreatingARequestRaisesTheEnvironmentsVersion()
    {
        var setup = new Setup();
        var before = setup.Environment.Version;

        await setup.CreatedAsync();

        Assert.AreEqual(before + 1, setup.Environment.Version, "An Admin's edit read before the request must fail on its version.");
    }

    [TestMethod]
    public async Task ACreationKeyAnotherPersonUsedIsRefused()
    {
        var setup = new Setup();
        var key = Guid.NewGuid();
        await setup.Drafts(new RequestUser(Requester, AppRoles.Requester))
            .CreateAsync(new(key, DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, DeploymentFixture.AccountName), CancellationToken.None);

        var error = await CodeAsync(() => setup.Drafts(new RequestUser(OtherMember, AppRoles.Requester))
            .CreateAsync(new(key, DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, "stother01"), CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.CreationKeyInUse, error);
        Assert.HasCount(1, setup.Store.Requests);
    }

    [TestMethod]
    public async Task ARequestForAnUnknownBlueprintIsRefused()
    {
        var setup = new Setup();

        var error = await CodeAsync(() => setup.Drafts(new RequestUser(Requester, AppRoles.Requester))
            .CreateAsync(new(Guid.NewGuid(), DeploymentFixture.EnvironmentId, "storage-public", DeploymentFixture.AccountName), CancellationToken.None));

        Assert.AreEqual(DeploymentErrorCodes.BlueprintUnknown, error);
        Assert.IsEmpty(setup.Store.Requests);
    }

    [TestMethod]
    public async Task AVersionNumberTakenByAnotherSessionMakesTheAddAConflictNotADoneCommand()
    {
        var setup = new Setup();
        var requestId = await setup.CreatedAsync();
        var expected = setup.Request(requestId).Version;
        setup.Store.DuplicateOnNextCommit = true;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.Drafts(new RequestUser(Requester, AppRoles.Requester))
            .AddVersionAsync(new(Guid.NewGuid(), requestId, expected), Setup.Inputs(requestId), StackSettings.Default, CancellationToken.None));

        Assert.AreEqual(DomainErrorKind.Conflict, error.Kind);
        Assert.AreEqual(ChangeRequestErrorCodes.VersionConflict, error.Code);
        Assert.AreEqual(0, setup.Store.Audit.Count(a => a.Action == AuditEntry.ChangeRequestVersionAdded));
        Assert.AreEqual(0, setup.Request(requestId).VersionCount, "The add rolled back.");
    }

    [TestMethod]
    public async Task MyRequestsListsOnlyTheRequestsIMadeNewestFirst()
    {
        var setup = new Setup();
        var first = await setup.CreatedAsync();
        var second = await setup.CreatedAsync(instanceName: "stbilling02");
        await setup.Drafts(new RequestUser(OtherMember, AppRoles.Requester))
            .CreateAsync(new(Guid.NewGuid(), DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, "stbilling03"), CancellationToken.None);

        var mine = await setup.Drafts(new RequestUser(Requester, AppRoles.Requester)).ListMineAsync(CancellationToken.None);

        Assert.AreEqual($"{second},{first}|False", $"{string.Join(',', mine.Requests.Select(r => r.ChangeRequestId))}|{mine.MoreThanListed}");
        Assert.IsTrue(mine.Requests.All(r => r.Origin == ChangeRequestOrigin.Form));
    }

    [TestMethod]
    public async Task TheInboxListsWhatTheApproverMayStillDecideOnAndRefusesARequesterOnly()
    {
        var setup = new Setup(isProduction: true);
        var waiting = await setup.SubmittedAsync();
        var approvedByMe = await setup.SubmittedAsync(instanceName: "stbilling02");
        await setup.ApproveAsync(approvedByMe, new RequestUser(Approver, AppRoles.Approver));
        var mine = await setup.SubmittedAsync(new RequestUser(Approver, AppRoles.Requester, AppRoles.Approver), instanceName: "stbilling03");
        await setup.DraftWithVersionAsync(instanceName: "stbilling04");

        var inbox = await setup.Approvals(new RequestUser(Approver, AppRoles.Approver)).ListAwaitingDecisionAsync(CancellationToken.None);
        var second = await setup.Approvals(new RequestUser(SecondApprover, AppRoles.Approver)).ListAwaitingDecisionAsync(CancellationToken.None);
        var requesterOnly = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            setup.Approvals(new RequestUser(Requester, AppRoles.Requester)).ListAwaitingDecisionAsync(CancellationToken.None));

        Assert.AreEqual($"{waiting}", string.Join(',', inbox.Requests.Select(r => r.ChangeRequestId)));
        Assert.AreEqual($"{waiting}:False,{approvedByMe}:True,{mine}:False", string.Join(',', second.Requests.Select(r => $"{r.ChangeRequestId}:{r.AwaitingSecondApproval}")));
        Assert.AreEqual($"{AuthErrorCodes.Forbidden}|{DomainErrorKind.Forbidden}", $"{requesterOnly.Code}|{requesterOnly.Kind}");
    }

    [TestMethod]
    public async Task ARefusedRoleTouchesNothing()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();
        var viewer = new RequestUser(Requester, AppRoles.Viewer);
        var commits = setup.Store.Commits;

        var codes = new[]
        {
            await CodeAsync(() => setup.Drafts(viewer).CreateAsync(new(Guid.NewGuid(), DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, "stother01"), CancellationToken.None)),
            await CodeAsync(() => setup.Drafts(viewer).CancelAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None)),
            await CodeAsync(() => setup.ApproveAsync(requestId, new RequestUser(Approver, AppRoles.Requester))),
        };

        Assert.IsTrue(codes.All(code => code == AuthErrorCodes.Forbidden), string.Join(", ", codes));
        Assert.AreEqual(commits, setup.Store.Commits);
    }

    [TestMethod]
    [DataRow(ActionOnUnmanage.DeleteResources)]
    [DataRow(ActionOnUnmanage.DeleteAll)]
    public async Task AVersionInAnUnmanageModeThatDeletesIsRefusedBeforeItIsStored(ActionOnUnmanage mode)
    {
        var setup = new Setup();
        var requestId = await setup.CreatedAsync();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.Drafts(new RequestUser(Requester, AppRoles.Requester))
            .AddVersionAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), Setup.Inputs(requestId), new StackSettings(mode, DenySettingsMode.None), CancellationToken.None));

        Assert.AreEqual($"{DeploymentErrorCodes.UnmanageModeNotPreviewable}|{DomainErrorKind.Rule}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual("0|0", $"{setup.Request(requestId).VersionCount}|{setup.Store.Audit.Count(a => a.Action == AuditEntry.ChangeRequestVersionAdded)}");
    }

    [TestMethod]
    [DataRow("rg-billing(dev)")]
    [DataRow("-rg-billing")]
    public async Task AVersionForAGroupNoScriptCanNameWholeIsRefusedBeforeItIsStored(string resourceGroup)
    {
        var setup = new Setup(resourceGroup: resourceGroup);
        var requestId = await setup.CreatedAsync();
        var inputs = DeploymentFixture.Inputs(DeploymentFixture.Values(), requestId: requestId, scope: ResourceGroupScope.Create(DeploymentFixture.Subscription, resourceGroup));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.Drafts(new RequestUser(Requester, AppRoles.Requester))
            .AddVersionAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), inputs, StackSettings.Default, CancellationToken.None));

        Assert.AreEqual($"{DeploymentErrorCodes.ResourceGroupNotScriptSafe}|{DomainErrorKind.Rule}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual(0, setup.Request(requestId).VersionCount);
    }

    // A version stored before the check existed: the approval rebuilds its bundle and refuses what no script would deploy.
    [TestMethod]
    public async Task AnApprovalOfAVersionInAnUnmanageModeThatDeletesIsRefused()
    {
        var setup = new Setup();
        var requestId = await setup.CreatedAsync();
        var request = setup.Request(requestId);
        var deleteAll = new StackSettings(ActionOnUnmanage.DeleteAll, DenySettingsMode.None);
        var hash = ApprovalBundle.Create(PreparedDeployment.Prepare(BlueprintFiles.Gate(), Setup.Inputs(requestId)), deleteAll, DeploymentScriptGenerator.Version).Sha256;
        request.AddVersion(request.Version, Guid.NewGuid(), Requester, hash, [new("accountName", ParameterProvenance.Person), new("sku", ParameterProvenance.Person)], At);
        setup.SucceededPreview(requestId, settings: deleteAll);
        await setup.Drafts(new RequestUser(Requester, AppRoles.Requester)).SubmitAsync(new(Guid.NewGuid(), requestId, request.Version), CancellationToken.None);

        var error = await CodeAsync(() => setup.ApproveAsync(requestId, new RequestUser(Approver, AppRoles.Approver)));

        Assert.AreEqual(DeploymentErrorCodes.UnmanageModeNotPreviewable, error);
        Assert.AreEqual("Submitted|0", $"{request.Status}|{request.Decisions.Count}");
    }

    [TestMethod]
    public async Task AStepKeyReusedForAnotherStepRequestOrPersonIsRefused()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();
        var otherId = await setup.DraftWithVersionAsync(new RequestUser(OtherMember, AppRoles.Requester), instanceName: "stbilling02");
        var submitKey = setup.Store.Audit.Last(a => a.Action == AuditEntry.ChangeRequestSubmitted && a.ChangeRequestId == requestId).CreationKey;
        var other = setup.Drafts(new RequestUser(OtherMember, AppRoles.Requester));
        var decisionKey = Guid.NewGuid();
        await setup.Approvals(new RequestUser(Approver, AppRoles.Approver))
            .RejectAsync(new(decisionKey, requestId, setup.Request(requestId).Version, setup.Request(requestId).LatestBundleHash!, "Use Standard_ZRS."), CancellationToken.None);
        var auditBefore = setup.Store.Audit.Count;

        var codes = new[]
        {
            await CodeAsync(() => setup.Drafts(new RequestUser(Requester, AppRoles.Requester)).CancelAsync(new(submitKey, requestId, setup.Request(requestId).Version), CancellationToken.None)),
            await CodeAsync(() => other.CancelAsync(new(submitKey, otherId, setup.Request(otherId).Version), CancellationToken.None)),
            await CodeAsync(() => other.SubmitAsync(new(submitKey, otherId, setup.Request(otherId).Version), CancellationToken.None)),
            await CodeAsync(() => setup.Approvals(new RequestUser(Approver, AppRoles.Approver))
                .ApproveAsync(new(decisionKey, requestId, setup.Request(requestId).Version, setup.Request(requestId).LatestBundleHash!), CancellationToken.None)),
            await CodeAsync(() => setup.Approvals(new RequestUser(SecondApprover, AppRoles.Approver))
                .RejectAsync(new(decisionKey, requestId, setup.Request(requestId).Version, setup.Request(requestId).LatestBundleHash!, "Use Standard_ZRS."), CancellationToken.None)),
        };

        Assert.IsTrue(codes.All(code => code == ChangeRequestErrorCodes.CreationKeyInUse), string.Join(", ", codes));
        Assert.AreEqual($"Rejected|Draft|{auditBefore}", $"{setup.Request(requestId).Status}|{setup.Request(otherId).Status}|{setup.Store.Audit.Count}");
    }

    [TestMethod]
    [DataRow("stack", DisplayName = "Another stack")]
    [DataRow("environment", DisplayName = "Another environment")]
    public async Task ACreationKeyTheSamePersonUsedForAnotherStackOrEnvironmentIsRefused(string other)
    {
        var setup = new Setup();
        var key = Guid.NewGuid();
        var drafts = setup.Drafts(new RequestUser(Requester, AppRoles.Requester));
        await drafts.CreateAsync(new(key, DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, DeploymentFixture.AccountName), CancellationToken.None);

        var error = await CodeAsync(() => drafts.CreateAsync(
            other == "stack"
                ? new(key, DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, "stother01")
                : new(key, DeploymentFixture.EnvironmentId + 1, BlueprintRegistry.StoragePrivate.Key, DeploymentFixture.AccountName),
            CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.CreationKeyInUse, error);
        Assert.HasCount(1, setup.Store.Requests);
    }

    [TestMethod]
    public async Task AnAdminCancelsTheOpenRequestsOfAPersonWhoLostAccessAndTheirStacksAreFree()
    {
        var setup = new Setup();
        var draft = await setup.DraftWithVersionAsync();
        var approved = await setup.SubmittedAsync(instanceName: "stbilling02");
        await setup.ApproveAsync(approved, new RequestUser(Approver, AppRoles.Approver));
        setup.Store.Members.RemoveAll(m => m.MemberObjectId == RequestUser.ObjectIdOf(Requester));
        var admin = setup.Drafts(new RequestUser(Outsider, AppRoles.Admin));
        Guid[] keys = [Guid.NewGuid(), Guid.NewGuid()];

        await admin.CancelAsync(new(keys[0], draft, setup.Request(draft).Version), CancellationToken.None);
        await admin.CancelAsync(new(keys[1], approved, setup.Request(approved).Version), CancellationToken.None);
        var next = await setup.CreatedAsync(new RequestUser(OtherMember, AppRoles.Requester));

        Assert.AreEqual("Cancelled|Cancelled", $"{setup.Request(draft).Status}|{setup.Request(approved).Status}");
        Assert.AreEqual(
            $"{AuditEntry.ChangeRequestCancelled}|{Outsider}|{draft};{AuditEntry.ChangeRequestCancelled}|{Outsider}|{approved}",
            string.Join(';', setup.Store.Audit.Where(a => keys.Contains(a.CreationKey)).Select(a => $"{a.Action}|{a.ActorUserId}|{a.ChangeRequestId}")));
        Assert.AreEqual(ChangeRequestStatus.Draft, setup.Request(next).Status);
    }

    [TestMethod]
    public async Task AnApproverWhoIsNotAnAdminStillCanNotCancelSomeoneElsesRequest()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();

        var error = await CodeAsync(() => setup.Drafts(new RequestUser(Approver, AppRoles.Approver, AppRoles.BackupApprover))
            .CancelAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.NotRequester, error);
        Assert.AreEqual(ChangeRequestStatus.Submitted, setup.Request(requestId).Status);
    }

    // A token keeps its roles until the session ends; the scope of a command comes from the roles Entra ID still assigns.
    [TestMethod]
    [DataRow(new[] { AppRoles.Approver })]
    [DataRow(new[] { AppRoles.Requester, AppRoles.Approver })]
    public async Task ATokenApproverWhomEntraListsOnlyAsRequesterCanNotCreateOutsideTheirProjects(string[] tokenRoles)
    {
        var setup = new Setup();

        var error = await CodeAsync(() => setup.DraftsCheckedInEntra(new RequestUser(Outsider, tokenRoles), AppRoles.Requester)
            .CreateAsync(new(Guid.NewGuid(), DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, "stother01"), CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.EnvironmentNotFound, error);
        Assert.IsEmpty(setup.Store.Requests);
    }

    [TestMethod]
    public async Task ATokenAdminWhomEntraListsOnlyAsRequesterCanNotCancelSomeoneElsesRequest()
    {
        var setup = new Setup();
        var requestId = await setup.DraftWithVersionAsync();

        var error = await CodeAsync(() => setup.DraftsCheckedInEntra(new RequestUser(OtherMember, AppRoles.Requester, AppRoles.Admin), AppRoles.Requester)
            .CancelAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.NotRequester, error);
        Assert.AreEqual(ChangeRequestStatus.Draft, setup.Request(requestId).Status);
    }

    private static async Task<string> CodeAsync(Func<Task> action) => (await Assert.ThrowsExactlyAsync<DomainException>(action)).Code;

    private sealed class Setup
    {
        public Setup(bool isProduction = false, string? resourceGroup = null)
        {
            var project = Project.Create(Guid.NewGuid(), DeploymentFixture.ProjectKey, "Billing");
            FakeRequestStore.SetId(project, ProjectId);
            Environment = project.AddEnvironment(
                project.Version, Guid.NewGuid(), DeploymentFixture.EnvironmentName, DeploymentFixture.Subscription, resourceGroup ?? DeploymentFixture.Scope.ResourceGroupName, EnvironmentKind.Dev, isProduction);
            FakeRequestStore.SetId(Environment, DeploymentFixture.EnvironmentId);
            Store.Projects.Add(project);
            Store.Environments.Add(Environment);
            foreach (var member in new[] { Requester, OtherMember, Approver })
            {
                Store.Members.Add((ProjectId, RequestUser.ObjectIdOf(member)));
            }

            Events = new RequestEventNotifier(NullLogger<RequestEventNotifier>.Instance);
            Events.Events.Subscribe(Published.Add);
            Tokens = new ScriptDownloadTokens(Time);
        }

        public FakeRequestStore Store { get; } = new();

        public ProjectEnvironment Environment { get; }

        public FakeTimeProvider Time { get; } = new(At);

        /// <summary>What the services published, in order: request id and version.</summary>
        public List<RequestEvent> Published { get; } = [];

        public RequestEventNotifier Events { get; }

        /// <summary>Who signed in last with which roles: the approvers a submission notifies.</summary>
        public SignedInUsers Users { get; } = new();

        public RecordingLogger<RequestNotifications> NotificationLog { get; } = new();

        public RequestNotifications Notifications => new(Store, Users, Time, NotificationLog);

        public RequestDraftNotices DraftNotices => new(Store, Notifications, Events);

        public FakeNameCheck Names { get; } = new();

        public RecordingLogger<RequestNameChecks> NameCheckLog { get; } = new();

        public RequestNameChecks NameChecks(RequestUser user) =>
            new(Store, Names, new RoleAuthorizer(user), new VisibleScopeResolver(user), Time, NameCheckLog);

        public ScriptDownloadTokens Tokens { get; }

        public ChangeRequest Request(int requestId) => Store.Requests.Single(r => r.Id == requestId);

        public static DeploymentInputs Inputs(int requestId, string accountName = DeploymentFixture.AccountName, string sku = "Standard_LRS") =>
            DeploymentFixture.Inputs(DeploymentFixture.Values(accountName, sku), requestId: requestId);

        public ChangeRequestDrafts Drafts(RequestUser user)
        {
            var authorizer = new RoleAuthorizer(user);
            return new ChangeRequestDrafts(
                Store, Store, Store, Store, Store, Store, Store, BlueprintFiles.Gate(), authorizer, new TokenRoleGuard(user), new VisibleScopeResolver(user), user, DraftNotices, NameChecks(user), new SubmitCheckGate(new NoReviews(), Store, Store, Time), Time);
        }

        /// <param name="entraRoles">The app roles Entra ID assigns the account now, whatever its token still holds.</param>
        public ChangeRequestDrafts DraftsCheckedInEntra(RequestUser user, params string[] entraRoles)
        {
            var authorizer = new RoleAuthorizer(user);
            var guard = new EntraActionGuard(
                authorizer, user, new ListedRoles(entraRoles), new UserSessions(new NoUsers(), Store, new SessionEndNotifier(NullLogger<SessionEndNotifier>.Instance), Time), new EntraCheckSettings(EntraApp),
                new StepUpCheck(new FakeStepUpEvidence(proof: null), Time), NullLogger<EntraActionGuard>.Instance);
            return new ChangeRequestDrafts(Store, Store, Store, Store, Store, Store, Store, BlueprintFiles.Gate(), authorizer, guard, new VisibleScopeResolver(user), user, DraftNotices, NameChecks(user), new SubmitCheckGate(new NoReviews(), Store, Store, Time), Time);
        }

        public ChangeRequestApprovals Approvals(RequestUser user, ISecretScanner? secrets = null)
        {
            var authorizer = new RoleAuthorizer(user);
            return new ChangeRequestApprovals(
                Store, Store, Store, Store, Store, BlueprintFiles.Gate(), secrets ?? new SecretScanner(CanarySet.None, new FakeTimeProvider()), authorizer, new TokenRoleGuard(user),
                new VisibleScopeResolver(user), user, Notifications, Events, Time);
        }

        /// <summary>The real guard, with the Entra check off as in Development: only the step-up verification decides.</summary>
        public ChangeRequestApprovals ApprovalsWithStepUp(RequestUser user, StepUpProof? proof)
        {
            var authorizer = new RoleAuthorizer(user);
            var guard = new EntraActionGuard(
                authorizer, user, new ListedRoles(), new UserSessions(new NoUsers(), Store, new SessionEndNotifier(NullLogger<SessionEndNotifier>.Instance), Time), new EntraCheckSettings(Application: null),
                new StepUpCheck(new FakeStepUpEvidence(proof), Time), NullLogger<EntraActionGuard>.Instance);
            return new ChangeRequestApprovals(
                Store, Store, Store, Store, Store, BlueprintFiles.Gate(), new SecretScanner(CanarySet.None, new FakeTimeProvider()), authorizer, guard,
                new VisibleScopeResolver(user), user, Notifications, Events, Time);
        }

        public ChangeRequestViews Views(RequestUser user) =>
            new(Store, Store, Store, Store, Store, Store, BlueprintFiles.Gate(), new DeploymentScriptGenerator(new SecretScanner(CanarySet.None, new FakeTimeProvider())),
                new RoleAuthorizer(user), new VisibleScopeResolver(user), user, Time);

        public ChangeRequestDownloads Downloads(RequestUser user) =>
            new(Store, Store, Store, Scripts, Tokens,
                new RoleAuthorizer(user), new TokenRoleGuard(user), new VisibleScopeResolver(user), user, Time);

        public ChangeRequestRuns Runs(RequestUser user) =>
            new(Store, new RoleAuthorizer(user), new TokenRoleGuard(user), new VisibleScopeResolver(user), user,
                new RequestRunRecorder(Store, Store, Store, Store, new VerificationQueuing(Store, Store, Trigger, Time), Events, Time),
                new RequestRetries(Store, Store, Store, Store, Scripts, Events, Time));

        public ApprovedScripts Scripts => new(Store, BlueprintFiles.Gate(), new DeploymentScriptGenerator(new SecretScanner(CanarySet.None, new FakeTimeProvider())));

        public CountingTrigger Trigger { get; } = new();

        public FakeVerificationReader Reader { get; } = new();

        public RecordingJobActor Actor { get; } = new();

        public RecordingLogger<VerificationWorker> WorkerLogs { get; } = new();

        public FakeJobLeaseStore Leases { get; } = new();

        public VerificationResults Results => new(Store, Store, Store, Store, Actor, Events, Time);

        /// <summary>Azure as the execution identity sees it, for the platform runs a pass deploys (DOP-170).</summary>
        public FakeDeploymentStacks Azure { get; } = new();

        public RecordingLogger<PlatformRunWorker> PlatformRunLogs { get; } = new();

        public PlatformRunQueuing PlatformRunQueue => new(Store, new VerificationQueuing(Store, Store, Trigger, Time), Trigger, Time);

        /// <summary>One pass of the preview job, which runs the verifications too.</summary>
        public Task<PreviewPassResult> PassAsync(CancellationToken cancellationToken = default)
        {
            var runner = new FakeOperationRunner(
                new PreviewRuns(Store, Store, Notifications, Events, Time),
                new VerificationRuns(Store, Store, Store, Events, Time),
                Results,
                new VerificationExecution(BlueprintFiles.Gate(), Reader),
                new JobLeases(Leases, Leases, Time),
                new PlatformRunJobRuns(Store, Store, Store, Events, Time),
                new PlatformRunExecution(BlueprintFiles.Gate(), Azure),
                new PlatformRunResults(Store, Store, Store, PlatformRunQueue, Actor, Events, Time));
            var verifications = new VerificationWorker(runner, Time, WorkerLogs);
            var platformRuns = new PlatformRunWorker(runner, Time, PlatformRunLogs);
            return new PreviewWorker(runner, Events, verifications, platformRuns, Time, NullLogger<PreviewWorker>.Instance).RunAsync(TestLeases.Timing, cancellationToken);
        }

        public Task<int> CreatedAsync(RequestUser? user = null, string instanceName = DeploymentFixture.AccountName) =>
            Drafts(user ?? new RequestUser(Requester, AppRoles.Requester))
                .CreateAsync(new(Guid.NewGuid(), DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, instanceName), CancellationToken.None);

        public async Task<int> DraftWithVersionAsync(RequestUser? user = null, string instanceName = DeploymentFixture.AccountName)
        {
            user ??= new RequestUser(Requester, AppRoles.Requester);
            var requestId = await CreatedAsync(user, instanceName);
            await Drafts(user).AddVersionAsync(new(Guid.NewGuid(), requestId, Request(requestId).Version), Inputs(requestId, instanceName), StackSettings.Default, CancellationToken.None);
            return requestId;
        }

        public async Task<int> SubmittedAsync(RequestUser? user = null, string instanceName = DeploymentFixture.AccountName)
        {
            user ??= new RequestUser(Requester, AppRoles.Requester);
            var requestId = await DraftWithVersionAsync(user, instanceName);
            SucceededPreview(requestId, instanceName: instanceName);
            await Drafts(user).SubmitAsync(new(Guid.NewGuid(), requestId, Request(requestId).Version), CancellationToken.None);
            return requestId;
        }

        public async Task<int> ApprovedAsync()
        {
            var requestId = await SubmittedAsync();
            await ApproveAsync(requestId, new RequestUser(Approver, AppRoles.Approver));
            return requestId;
        }

        public Task ApproveAsync(int requestId, RequestUser approver) =>
            Approvals(approver).ApproveAsync(new(Guid.NewGuid(), requestId, Request(requestId).Version, Request(requestId).LatestBundleHash!), CancellationToken.None);

        public void SucceededPreview(int requestId, string? bundleHash = null, string instanceName = DeploymentFixture.AccountName, StackSettings? settings = null)
        {
            var run = QueuedPreview(requestId, bundleHash, instanceName, settings);
            run.Start(run.Version, Guid.NewGuid(), At);
            run.Succeed(run.Version, [], At);
        }

        public void FailedPreview(int requestId)
        {
            var run = QueuedPreview(requestId);
            run.Start(run.Version, Guid.NewGuid(), At);
            run.Fail(run.Version, PreviewFailureCodes.AzureError, azureErrorCode: null, At);
        }

        public void NotFinishedPreview(int requestId)
        {
            var run = QueuedPreview(requestId);
            run.Expire(run.Version, run.ExpiresAtUtc);
        }

        public PreviewRun QueuedPreview(int requestId, string? bundleHash = null, string instanceName = DeploymentFixture.AccountName, StackSettings? settings = null)
        {
            var request = Request(requestId);
            var run = PreviewRun.Queue(
                Guid.NewGuid(), requestId, request.VersionCount, bundleHash ?? request.LatestBundleHash!, request.RequesterUserId,
                PreviewDeployment.Write(Inputs(requestId, instanceName), settings ?? StackSettings.Default), At);
            Store.AddRun(run);
            return run;
        }
    }
}
