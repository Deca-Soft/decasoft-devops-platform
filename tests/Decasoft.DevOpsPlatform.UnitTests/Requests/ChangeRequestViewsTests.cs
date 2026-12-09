using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.UnitTests.Deployments;
using Decasoft.DevOpsPlatform.UnitTests.Secrets;
using static Decasoft.DevOpsPlatform.UnitTests.Secrets.FakeSecrets;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

// The request pages' reads and the scripts download (DOP-101), and the reason a rejection needs.
public sealed partial class ChangeRequestServiceTests
{
    private static readonly string LooksLikeAToken = "ghp_" + string.Concat(Enumerable.Range(0, 36).Select(i => "Qm7Xk2Vb9TzR4wLp"[(i * 7) % 16]));
    private static readonly string ReasonCanary = Canary("rejection-reason");

    // A reason is capped at its length limit before it is scanned, so the too-long scan row proves only which code a scan
    // answering so gives.
    public static IEnumerable<object?[]> RefusedRejectionReasons =>
    [
        ["no reason", null, ScanAnswers.Finishing, ChangeRequestErrorCodes.ReasonRequired, DomainErrorKind.Validation, null],
        ["a blank reason", "   ", ScanAnswers.Finishing, ChangeRequestErrorCodes.ReasonRequired, DomainErrorKind.Validation, null],
        ["a reason longer than the limit", new string('x', ChangeRequestApprovals.ReasonMaxLength + 1), ScanAnswers.Finishing, ChangeRequestErrorCodes.ReasonTooLong, DomainErrorKind.Validation, new string('x', ChangeRequestApprovals.ReasonMaxLength + 1)],
        ["a reason that looks like a secret", $"Use this token: {LooksLikeAToken}", ScanAnswers.Finishing, ChangeRequestErrorCodes.ReasonHoldsSecret, DomainErrorKind.Rule, LooksLikeAToken],
        ["a canary found by a scan out of time", $"Use {ReasonCanary}.", ScanAnswers.OutOfTime, ChangeRequestErrorCodes.ReasonHoldsSecret, DomainErrorKind.Rule, ReasonCanary],
        ["a scan out of time", "Use Standard_ZRS.", ScanAnswers.OutOfTime, ChangeRequestErrorCodes.ReasonScanOutOfTime, DomainErrorKind.Rule, "Standard_ZRS"],
        ["a scan answering too long", "Use Standard_ZRS.", ScanAnswers.TooLong, ChangeRequestErrorCodes.ReasonScanTooLong, DomainErrorKind.Rule, "Standard_ZRS"],
    ];

    [TestMethod]
    [DynamicData(nameof(RefusedRejectionReasons))]
    public async Task ARejectionWhoseReasonIsRefusedSaysWhyWithoutRepeatingItAndRecordsNothing(
        string label, string? reason, string answer, string code, DomainErrorKind kind, string? withheld)
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();
        var auditBefore = setup.Store.Audit.Count;
        var approvals = setup.Approvals(new RequestUser(Approver, AppRoles.Approver), ScanAnswers.Scanner(answer, CanarySet.FromValues([ReasonCanary])));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => approvals
            .RejectAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version, setup.Request(requestId).LatestBundleHash!, reason), CancellationToken.None));

        Assert.AreEqual($"{code}|{kind}", $"{error.Code}|{error.Kind}", label);
        Assert.AreEqual($"Submitted|{auditBefore}", $"{setup.Request(requestId).Status}|{setup.Store.Audit.Count}", label);
        if (withheld is not null)
        {
            Assert.DoesNotContain(withheld, error.Message, label);
        }
    }

    [TestMethod]
    public async Task TheRequesterReadsTheRejectionReasonInTheHistoryWithTheApproverUnnamed()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();
        await setup.Approvals(new RequestUser(Approver, AppRoles.Approver))
            .RejectAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version, setup.Request(requestId).LatestBundleHash!, "  Use Standard_ZRS in production.  "), CancellationToken.None);

        var page = await setup.Views(new RequestUser(Requester, AppRoles.Requester)).GetPageAsync(requestId, CancellationToken.None);

        var rejection = page.History.Single(entry => entry.Action == AuditEntry.ChangeRequestRejected);
        Assert.AreEqual($"Use Standard_ZRS in production.|{RequestActor.Other}", $"{rejection.Reason}|{rejection.Actor}");
        Assert.AreEqual(RequestActor.You, page.History[0].Actor);
        Assert.AreEqual(AuditEntry.ChangeRequestCreated, page.History[0].Action);
    }

    [TestMethod]
    public async Task TheFormOffersARequesterOnlyTheProjectsTheyAreAMemberOf()
    {
        var setup = new Setup();
        var other = Project.Create(Guid.NewGuid(), "payments", "Payments");
        FakeRequestStore.SetId(other, ProjectId + 1);
        setup.Store.Projects.Add(other);

        var requesterForm = await setup.Views(new RequestUser(Requester, AppRoles.Requester)).GetFormAsync(CancellationToken.None);
        var approverForm = await setup.Views(new RequestUser(Outsider, AppRoles.Approver)).GetFormAsync(CancellationToken.None);
        var viewerForm = await setup.Views(new RequestUser(Outsider, AppRoles.Viewer)).GetFormAsync(CancellationToken.None);

        Assert.AreEqual("Billing", string.Join(",", requesterForm.Projects.Select(p => p.Name)));
        Assert.AreEqual(DeploymentFixture.EnvironmentId, requesterForm.Projects.Single().Environments.Single().EnvironmentId);
        Assert.AreEqual("Billing,Payments", string.Join(",", approverForm.Projects.Select(p => p.Name)));
        Assert.IsEmpty(viewerForm.Projects);
    }

    [TestMethod]
    public async Task ARequestOutsideTheReadersScopeReadsAsNotFound()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();

        var code = await CodeAsync(() => setup.Views(new RequestUser(Outsider, AppRoles.Requester)).GetPageAsync(requestId, CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.NotFound, code);
    }

    [TestMethod]
    public async Task AnotherMemberSeesTheRequestButNotItsValuesPreviewOrScripts()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();

        var otherMember = await setup.Views(new RequestUser(OtherMember, AppRoles.Requester)).GetPageAsync(requestId, CancellationToken.None);
        var requester = await setup.Views(new RequestUser(Requester, AppRoles.Requester)).GetPageAsync(requestId, CancellationToken.None);

        Assert.AreEqual("False|False|True|True", $"{otherMember.IsMine}|{otherMember.ShowsDeployment}|{otherMember.Deployment is null}|{otherMember.LatestPreview is null}");
        Assert.AreEqual("True|True", $"{requester.IsMine}|{requester.ShowsDeployment}");
        Assert.AreEqual(DeploymentFixture.AccountName, requester.Deployment!.Values["accountName"]);
        Assert.AreEqual(
            $"{DeploymentScriptGenerator.BashFileName},{DeploymentScriptGenerator.PowerShellFileName},template.json,params.json",
            string.Join(",", requester.Deployment.Script!.Files.Select(f => f.Name)));
        Assert.AreEqual(setup.Request(requestId).LatestBundleHash, requester.Deployment.Script.BundleHash);
    }

    [TestMethod]
    public async Task ThePageSaysWhoMayPreviewTheLatestVersion()
    {
        var setup = new Setup();
        var admin = new RequestUser(Admin, AppRoles.Admin);
        var adminsDraft = await setup.DraftWithVersionAsync(admin);
        var requestersDraft = await setup.DraftWithVersionAsync(instanceName: "stbilling02");

        var adminOwn = await setup.Views(admin).GetPageAsync(adminsDraft, CancellationToken.None);
        var requesterOwn = await setup.Views(new RequestUser(Requester, AppRoles.Requester)).GetPageAsync(requestersDraft, CancellationToken.None);
        var approverOther = await setup.Views(new RequestUser(Approver, AppRoles.Approver)).GetPageAsync(requestersDraft, CancellationToken.None);

        Assert.AreEqual(
            $"||{PreviewErrorCodes.NotAuthor}",
            $"{adminOwn.PreviewRefusalCode}|{requesterOwn.PreviewRefusalCode}|{approverOther.PreviewRefusalCode}");
    }

    [TestMethod]
    public async Task TheFirstApproverOfAProductionChangeIsToldTheyAlreadyApprovedIt()
    {
        var setup = new Setup(isProduction: true);
        var requestId = await setup.SubmittedAsync();
        await setup.ApproveAsync(requestId, new RequestUser(Approver, AppRoles.Approver));

        var first = await setup.Views(new RequestUser(Approver, AppRoles.Approver)).GetPageAsync(requestId, CancellationToken.None);
        var second = await setup.Views(new RequestUser(SecondApprover, AppRoles.Approver)).GetPageAsync(requestId, CancellationToken.None);

        Assert.AreEqual("True|True|False", $"{first.Request.Summary.AwaitingSecondApproval}|{first.ApprovedLatest}|{second.ApprovedLatest}");
    }

    [TestMethod]
    public async Task APreparedDownloadIsAuditedOnceAndItsTokenHandsOutTheApprovedVersionsScriptsOnce()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        var request = setup.Request(requestId);
        var downloads = setup.Downloads(new RequestUser(Requester, AppRoles.Requester));
        var auditBefore = setup.Store.Audit.Count;

        var token = await downloads.PrepareDownloadAsync(requestId, request.VersionCount, request.LatestBundleHash!, CancellationToken.None);
        var download = await downloads.DownloadAsync(requestId, token, CancellationToken.None);
        var reused = await CodeAsync(() => downloads.DownloadAsync(requestId, token, CancellationToken.None));

        var audited = setup.Store.Audit.Skip(auditBefore).ToList();
        Assert.AreEqual(
            $"{AuditEntry.ChangeRequestScriptDownloaded}|{Requester}|{requestId}|1|{request.LatestBundleHash}",
            $"{Assert.ContainsSingle(audited).Action}|{audited[0].ActorUserId}|{audited[0].ChangeRequestId}|{audited[0].ChangeRequestVersion}|{audited[0].BundleHash}");
        Assert.AreEqual($"1|{request.LatestBundleHash}|4", $"{download.VersionNumber}|{download.BundleHash}|{download.Files.Count}");
        Assert.AreEqual(ChangeRequestErrorCodes.DownloadTokenInvalid, reused, "A token is used once.");
    }

    [TestMethod]
    public async Task EachPreparedDownloadWritesExactlyOneAuditRow()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        var request = setup.Request(requestId);
        var downloads = setup.Downloads(new RequestUser(Approver, AppRoles.Approver));
        var auditBefore = setup.Store.Audit.Count;

        await downloads.PrepareDownloadAsync(requestId, request.VersionCount, request.LatestBundleHash!, CancellationToken.None);
        await downloads.PrepareDownloadAsync(requestId, request.VersionCount, request.LatestBundleHash!, CancellationToken.None);

        Assert.HasCount(2, setup.Store.Audit.Skip(auditBefore).Where(a => a.Action == AuditEntry.ChangeRequestScriptDownloaded && a.ActorUserId == Approver).ToList());
        Assert.HasCount(auditBefore + 2, setup.Store.Audit);
    }

    [TestMethod]
    public async Task AFailedAuditWriteHandsOutNoToken()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        var request = setup.Request(requestId);
        setup.Store.DuplicateOnNextCommit = true;

        var code = await CodeAsync(() => setup.Downloads(new RequestUser(Requester, AppRoles.Requester))
            .PrepareDownloadAsync(requestId, request.VersionCount, request.LatestBundleHash!, CancellationToken.None));

        Assert.AreEqual(PersistenceErrorCodes.DuplicateKey, code);
        Assert.AreEqual(0, setup.Tokens.Count);
    }

    [TestMethod]
    public async Task ATokenPreparedForOneVersionHandsOutNothingOnceANewVersionIsSaved()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        var request = setup.Request(requestId);
        var downloads = setup.Downloads(new RequestUser(Requester, AppRoles.Requester));
        var token = await downloads.PrepareDownloadAsync(requestId, request.VersionCount, request.LatestBundleHash!, CancellationToken.None);
        await setup.Drafts(new RequestUser(Requester, AppRoles.Requester))
            .AddVersionAsync(new(Guid.NewGuid(), requestId, request.Version), Setup.Inputs(requestId, sku: "Standard_ZRS"), StackSettings.Default, CancellationToken.None);
        setup.SucceededPreview(requestId);
        var auditBefore = setup.Store.Audit.Count;

        var code = await CodeAsync(() => downloads.DownloadAsync(requestId, token, CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.ScriptsNotApproved, code);
        Assert.HasCount(auditBefore, setup.Store.Audit);
    }

    [TestMethod]
    public async Task AnotherUsersTokenAForgedOneAndAnExpiredOneAreRefused()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        var request = setup.Request(requestId);
        var requester = setup.Downloads(new RequestUser(Requester, AppRoles.Requester));
        var token = await requester.PrepareDownloadAsync(requestId, request.VersionCount, request.LatestBundleHash!, CancellationToken.None);
        var expiring = await requester.PrepareDownloadAsync(requestId, request.VersionCount, request.LatestBundleHash!, CancellationToken.None);

        var anotherUser = await CodeAsync(() => setup.Downloads(new RequestUser(Approver, AppRoles.Approver)).DownloadAsync(requestId, token, CancellationToken.None));
        var anotherRequest = await CodeAsync(() => requester.DownloadAsync(requestId + 1, token, CancellationToken.None));
        var forged = await CodeAsync(() => requester.DownloadAsync(requestId, "bm90LWEtdG9rZW4tdGhlLXBsYXRmb3JtLWlzc3VlZA", CancellationToken.None));
        var missing = await CodeAsync(() => requester.DownloadAsync(requestId, null, CancellationToken.None));
        setup.Time.Advance(ScriptDownloadTokens.Lifetime);
        var expired = await CodeAsync(() => requester.DownloadAsync(requestId, expiring, CancellationToken.None));

        Assert.AreEqual(
            string.Join('|', Enumerable.Repeat(ChangeRequestErrorCodes.DownloadTokenInvalid, 5)),
            string.Join('|', anotherUser, anotherRequest, forged, missing, expired));
    }

    [TestMethod]
    public async Task ATokenRefusedForAnotherUserOrRequestStillWorksForItsOwnerAndOneItsOwnerPresentedIsSpentWhateverTheAnswer()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        var request = setup.Request(requestId);
        var requester = setup.Downloads(new RequestUser(Requester, AppRoles.Requester));
        var token = await requester.PrepareDownloadAsync(requestId, request.VersionCount, request.LatestBundleHash!, CancellationToken.None);
        var outdated = await requester.PrepareDownloadAsync(requestId, request.VersionCount, request.LatestBundleHash!, CancellationToken.None);
        var approvedHash = request.LatestBundleHash;

        var anotherUser = await CodeAsync(() => setup.Downloads(new RequestUser(Approver, AppRoles.Approver)).DownloadAsync(requestId, token, CancellationToken.None));
        var anotherRequest = await CodeAsync(() => requester.DownloadAsync(requestId + 1, token, CancellationToken.None));
        var owners = await requester.DownloadAsync(requestId, token, CancellationToken.None);
        await setup.Drafts(new RequestUser(Requester, AppRoles.Requester))
            .AddVersionAsync(new(Guid.NewGuid(), requestId, request.Version), Setup.Inputs(requestId, sku: "Standard_ZRS"), StackSettings.Default, CancellationToken.None);
        var refusedAfterUse = await CodeAsync(() => requester.DownloadAsync(requestId, outdated, CancellationToken.None));
        var presentedAgain = await CodeAsync(() => requester.DownloadAsync(requestId, outdated, CancellationToken.None));

        Assert.AreEqual($"{ChangeRequestErrorCodes.DownloadTokenInvalid}|{ChangeRequestErrorCodes.DownloadTokenInvalid}", $"{anotherUser}|{anotherRequest}");
        Assert.AreEqual(approvedHash, owners.BundleHash, "The refusals for another user and another request kept the token.");
        Assert.AreEqual(ChangeRequestErrorCodes.ScriptsNotApproved, refusedAfterUse, "Arranged: the owner's token was refused after it was taken.");
        Assert.AreEqual(ChangeRequestErrorCodes.DownloadTokenInvalid, presentedAgain, "Taken by its owner, the token is spent even though that answer was a refusal.");
    }

    [TestMethod]
    public async Task AMemberWhoDidNotRequestTheChangeMayNotDownloadItsScriptsAndNothingIsAudited()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        var request = setup.Request(requestId);
        var auditBefore = setup.Store.Audit.Count;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.Downloads(new RequestUser(OtherMember, AppRoles.Requester))
            .PrepareDownloadAsync(requestId, request.VersionCount, request.LatestBundleHash!, CancellationToken.None));

        Assert.AreEqual($"{AuthErrorCodes.Forbidden}|{DomainErrorKind.Forbidden}", $"{error.Code}|{error.Kind}");
        Assert.HasCount(auditBefore, setup.Store.Audit);
        Assert.AreEqual(0, setup.Tokens.Count);
    }

    [TestMethod]
    public async Task AHiddenRequestsScriptsReadAsNotFound()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        var request = setup.Request(requestId);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.Downloads(new RequestUser(Outsider, AppRoles.Requester))
            .PrepareDownloadAsync(requestId, request.VersionCount, request.LatestBundleHash!, CancellationToken.None));

        Assert.AreEqual($"{ChangeRequestErrorCodes.NotFound}|{DomainErrorKind.NotFound}", $"{error.Code}|{error.Kind}");
    }

    [TestMethod]
    public async Task ADraftWithoutAPreviewHasNoScriptsToDownload()
    {
        var setup = new Setup();
        var requestId = await setup.DraftWithVersionAsync();
        var request = setup.Request(requestId);
        var auditBefore = setup.Store.Audit.Count;

        var code = await CodeAsync(() => setup.Downloads(new RequestUser(Requester, AppRoles.Requester))
            .PrepareDownloadAsync(requestId, request.VersionCount, request.LatestBundleHash!, CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.ScriptsNotApproved, code);
        Assert.HasCount(auditBefore, setup.Store.Audit);
    }

    [TestMethod]
    public async Task AnApprovedVersionOrHashOtherThanTheOneShownIsAConflict()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        var request = setup.Request(requestId);
        var downloads = setup.Downloads(new RequestUser(Requester, AppRoles.Requester));

        var otherVersion = await CodeAsync(() => downloads.PrepareDownloadAsync(requestId, request.VersionCount + 1, request.LatestBundleHash!, CancellationToken.None));
        var otherHash = await CodeAsync(() => downloads.PrepareDownloadAsync(requestId, request.VersionCount, new string('e', 64), CancellationToken.None));

        Assert.AreEqual($"{ChangeRequestErrorCodes.BundleChanged}|{ChangeRequestErrorCodes.BundleChanged}", $"{otherVersion}|{otherHash}");
    }

    [TestMethod]
    public async Task ScriptsThatNoLongerHashToTheVersionsBundleAreNeitherShownNorHandedOut()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        var request = setup.Request(requestId);
        setup.SucceededPreview(requestId, instanceName: "stother01");

        var page = await setup.Views(new RequestUser(Requester, AppRoles.Requester)).GetPageAsync(requestId, CancellationToken.None);
        var code = await CodeAsync(() => setup.Downloads(new RequestUser(Requester, AppRoles.Requester))
            .PrepareDownloadAsync(requestId, request.VersionCount, request.LatestBundleHash!, CancellationToken.None));

        Assert.AreEqual($"True|{ChangeRequestErrorCodes.ScriptsChanged}", $"{page.Deployment!.Script is null}|{page.Deployment.ScriptRefusalCode}");
        Assert.AreEqual(ChangeRequestErrorCodes.ScriptsChanged, code);
    }

    [TestMethod]
    public async Task ScriptsOfARequestNotYetApprovedAreNotHandedOutAndNothingIsAudited()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();
        var request = setup.Request(requestId);
        var auditBefore = setup.Store.Audit.Count;

        var code = await CodeAsync(() => setup.Downloads(new RequestUser(Requester, AppRoles.Requester))
            .PrepareDownloadAsync(requestId, request.VersionCount, request.LatestBundleHash!, CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.ScriptsNotApproved, code);
        Assert.HasCount(auditBefore, setup.Store.Audit);
    }

    [TestMethod]
    public async Task EachCommittedRequestCommandPublishesTheRequestAndItsNewVersionAndARefusalPublishesNothing()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();
        await setup.ApproveAsync(requestId, new RequestUser(Approver, AppRoles.Approver));
        var publishedBefore = setup.Published.Count;

        var refused = await CodeAsync(() => setup.Approvals(new RequestUser(SecondApprover, AppRoles.Approver))
            .ApproveAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version - 1, setup.Request(requestId).LatestBundleHash!), CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.VersionConflict, refused, "Arranged: the stale approval is refused.");
        Assert.HasCount(publishedBefore, setup.Published);
        Assert.AreEqual(4, publishedBefore, "Created, version added, submitted, approved.");
        Assert.IsTrue(setup.Published.All(e => e.Kind == RequestEventKind.RequestChanged && e.ChangeRequestId == requestId));
        CollectionAssert.AreEqual(setup.Published.Select(e => e.Version).Order().ToList(), setup.Published.Select(e => e.Version).ToList(), "Versions only grow.");
        Assert.AreEqual(setup.Request(requestId).Version, setup.Published[^1].Version);
    }

    [TestMethod]
    public async Task TheHistoryKeepsTheNewestEntriesSoALateRejectionAndItsReasonStillShow()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();
        var hash = setup.Request(requestId).LatestBundleHash!;
        while (setup.Store.Audit.Count(a => a.ChangeRequestId == requestId) < AuditEntry.RequestHistoryMaxCount + 5)
        {
            setup.Store.Audit.Add(AuditEntry.ScriptDownloaded(Guid.NewGuid(), Approver, requestId, 1, hash, At));
        }

        await setup.Approvals(new RequestUser(Approver, AppRoles.Approver))
            .RejectAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version, hash, "Use Standard_ZRS in production."), CancellationToken.None);
        var page = await setup.Views(new RequestUser(Requester, AppRoles.Requester)).GetPageAsync(requestId, CancellationToken.None);

        Assert.HasCount(AuditEntry.RequestHistoryMaxCount, page.History);
        Assert.IsTrue(page.MoreHistoryThanListed);
        Assert.AreEqual($"{AuditEntry.ChangeRequestRejected}|Use Standard_ZRS in production.", $"{page.History[^1].Action}|{page.History[^1].Reason}");
        Assert.AreEqual(AuditEntry.ChangeRequestScriptDownloaded, page.History[0].Action, "The oldest entries are the ones left out.");
    }

    [TestMethod]
    public async Task TheFormListsTheReadersEnvironmentsEvenWhenOtherProjectsHoldMoreThanTheListCap()
    {
        var setup = new Setup();
        var crowded = Project.Create(Guid.NewGuid(), "aaa", "Crowded");
        FakeRequestStore.SetId(crowded, ProjectId - 1);
        setup.Store.Projects.Add(crowded);
        for (var index = 0; index <= ProjectEnvironment.ListMaxCount; index++)
        {
            var environment = crowded.AddEnvironment(crowded.Version, Guid.NewGuid(), $"env{index:D4}", DeploymentFixture.Subscription, $"rg-crowded-{index}", EnvironmentKind.Dev, isProduction: false);
            FakeRequestStore.SetId(environment, 10_000 + index);
            setup.Store.Environments.Add(environment);
        }

        var form = await setup.Views(new RequestUser(Requester, AppRoles.Requester)).GetFormAsync(CancellationToken.None);

        Assert.AreEqual(DeploymentFixture.EnvironmentId, Assert.ContainsSingle(Assert.ContainsSingle(form.Projects).Environments).EnvironmentId);
    }

    // One field kind the form can't show would throw for every blueprint on the page, not only its own.
    [TestMethod]
    public async Task TheFormOffersEveryRegistryBlueprintWithItsRulesAndAddressLists()
    {
        var setup = new Setup();

        var form = await setup.Views(new RequestUser(Requester, AppRoles.Requester)).GetFormAsync(CancellationToken.None);

        CollectionAssert.AreEqual(BlueprintRegistry.All.Select(blueprint => blueprint.Key).ToList(), form.Blueprints.Select(blueprint => blueprint.Key).ToList());
        var appService = form.Blueprints.Single(blueprint => blueprint.Key == "appservice-private");
        var addresses = appService.Fields.Single(field => field.Name == "allowedAddresses");
        var appName = appService.Fields.Single(field => field.Name == "appName");
        Assert.IsTrue(addresses.IsAddressList);
        Assert.AreEqual(BlueprintRegistry.MaxAllowedAddresses, addresses.MaxAddresses);
        Assert.AreEqual(AddressListField.AllowedCharacters, addresses.AllowedCharacters);
        Assert.IsFalse(appName.IsAddressList);
        Assert.AreEqual(BlueprintRegistry.NoEdgeHyphenPattern, appName.Pattern);
        Assert.AreEqual(BlueprintRegistry.NoEdgeHyphenHint, appName.PatternHint);
    }

    [TestMethod]
    [DataRow("stack-billing.e12.storage-private.stbilling01", "billing", "storage-private", "stbilling01")]
    [DataRow("not-a-stack", "", "", "")]
    public void AStackNameSplitsIntoProjectBlueprintAndInstance(string stackName, string project, string blueprint, string instance)
    {
        var parts = RequestStacks.Parts(stackName);

        Assert.AreEqual($"{project}|{blueprint}|{instance}", $"{parts.ProjectKey}|{parts.BlueprintKey}|{parts.InstanceName}");
    }
}
