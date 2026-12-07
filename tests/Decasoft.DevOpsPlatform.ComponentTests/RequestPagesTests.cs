using System.Reflection;
using AngleSharp.Dom;
using Bunit;
using Bunit.Rendering;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Pages;
using Decasoft.DevOpsPlatform.Web.UI.Requests;
using Microsoft.AspNetCore.Components;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Decasoft.DevOpsPlatform.ComponentTests;

[TestClass]
public sealed class RequestPagesTests : ComponentTest
{
    private const int RequestId = 5;
    private const int RequestVersion = 3;
    private const string Dialogs = $"[data-testid={TestIds.RequestDialog}]";
    private static readonly string LatestHash = new('b', 64);
    private static readonly Guid Subscription = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

    [TestMethod]
    public void AHostileResourceIdRendersAsTextWithItsHiddenCharactersWrittenOut()
    {
        const string hostile = "/subscriptions/x/resourceGroups/rg/providers/<script>alert(1)</script><b>bold</b>\u202Egnp.exe\u200B<img src=x onerror=alert(2)>";
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(changes: [new PreviewChangeDto(PreviewChangeKind.Create, hostile)]));
        using var context = CreateContext();

        var page = RenderDetail(context);

        var changes = page.Find($"[data-testid={TestIds.RequestChanges}]");
        Assert.IsEmpty(changes.QuerySelectorAll("script, b, img"), "Azure text must never become markup.");
        var shown = changes.QuerySelector(".resource-id")!.TextContent;
        Assert.Contains("<script>alert(1)</script><b>bold</b>", shown);
        Assert.Contains("[U+202E]gnp.exe[U+200B]<img src=x onerror=alert(2)>", shown);
        Assert.DoesNotContain("\u202E", shown);
        Assert.DoesNotContain("\u200B", shown);
    }

    [TestMethod]
    public void TheRequesterNeverSeesApproveOrRejectOnTheirOwnRequestEvenWithAnApproverRole()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestApprove}], [data-testid={TestIds.RequestReject}]"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestNoAiCheck}]"), "The requester filled the form in; the note is for the approver.");
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.RequestCancel}]"));
    }

    [TestMethod]
    [DataRow(true, false, true)]
    [DataRow(false, false, false)]
    [DataRow(true, true, false)]
    public void ApproveAndRejectShowOnlyToAnotherPersonWhoseRolesDecideAndWhoHasNotApprovedTheVersion(bool decides, bool approvedLatest, bool shown)
    {
        Decides(decides);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(approvedLatest: approvedLatest));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.HasCount(shown ? 2 : 0, page.FindAll($"[data-testid={TestIds.RequestApprove}], [data-testid={TestIds.RequestReject}]"));
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.RequestNoAiCheck}]"));
    }

    [TestMethod]
    public void ASupersededVersionIsMarkedAndThePageSaysItsApprovalNoLongerApplies()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(superseded: true));
        using var context = CreateContext();

        var page = RenderDetail(context);

        var versions = page.FindAll($"[data-testid={TestIds.RequestVersions}] li").Select(v => v.TextContent.Trim()).ToList();
        Assert.AreEqual("v1 · superseded|v2 · current", string.Join('|', versions));
        Assert.AreEqual(
            "Version 1 was approved, then replaced by version 2: that approval no longer applies.",
            page.Find($"[data-testid={TestIds.RequestSuperseded}]").TextContent.Trim());
    }

    [TestMethod]
    public void AProductionRequestWithOneApprovalSaysOneOfTwo()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(production: true, awaitingSecond: true));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual("1 of 2 approvals", page.Find($"[data-testid={TestIds.RequestStatus}]").TextContent.Trim());
        Assert.StartsWith("Production change: 1 of 2 approvals.", page.Find($"[data-testid={TestIds.RequestApprovals}]").TextContent.Trim());
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.RequestProduction}]"));
    }

    [TestMethod]
    public void RejectWithoutAReasonRunsNothingAndRejectWithOneSendsIt()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page());
        Runner.Complete<ChangeRequestApprovals>();
        using var context = CreateContext();
        var page = RenderDetail(context);
        page.Find($"[data-testid={TestIds.RequestReject}]").Click();

        FooterButton(page, "Reject request").Click();

        Assert.IsEmpty(Runner.CommandsRunOn<ChangeRequestApprovals>());
        Assert.Contains("Write a reason for the requester.", page.Find(Dialogs).TextContent);
        page.Find($"[data-testid={TestIds.RequestDialogReason}]").Input("Use Standard_ZRS in production.");
        FooterButton(page, "Reject request").Click();
        var call = Assert.ContainsSingle(Runner.CommandsRunOn<ChangeRequestApprovals>());
        Assert.Contains("Use Standard_ZRS in production.", call.Captured.OfType<string>());
        Assert.Contains(LatestHash, call.Captured.OfType<string>());
        Assert.Contains(RequestVersion, call.Captured.OfType<int>());
        Assert.IsEmpty(page.FindAll(Dialogs));
    }

    [TestMethod]
    public void ANewVersionRefusedForAStaleExpectedVersionTellsTheReaderToReload()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Draft));
        Runner.Fail<ChangeRequestDrafts, int>(new DomainException(ChangeRequestErrorCodes.VersionConflict, DomainErrorKind.Conflict, "The request changed."));
        using var context = CreateContext();
        var page = RenderDetail(context);
        page.Find($"[data-testid={TestIds.RequestEditParameters}]").Click();

        page.Find($"[data-testid={TestIds.RequestSaveVersion}]").Click();

        var stale = page.Find($"[data-testid={TestIds.RequestStale}]");
        Assert.StartsWith(DomainErrorTranslator.ChangedElsewhere, stale.TextContent.Trim());
        Assert.HasCount(1, stale.QuerySelectorAll($"[data-testid={TestIds.RequestReload}]"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestError}]"));
        Assert.IsFalse(Runner.WasCalled<RequestPreviews, int>(), "A refused version is never previewed.");
    }

    [TestMethod]
    public void AnotherMembersViewSaysWhoSeesTheDetailsAndOffersNoDownload()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(showsDeployment: false));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestDownload}]"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestChanges}]"));
        Assert.Contains("Only the requester and the approvers see this request's scripts.", page.Find($"[data-testid={TestIds.RequestScripts}]").TextContent);
    }

    [TestMethod]
    public void TheDownloadLinkIsABrowserDownloadOfTheRequestsScripts()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page());
        using var context = CreateContext();

        var page = RenderDetail(context);

        var link = page.Find($"[data-testid={TestIds.RequestDownload}]");
        Assert.IsTrue(link.HasAttribute("download"), "Without it Blazor's router would take the link as a page.");
        Assert.StartsWith($"/requests/{RequestId}/download?key=", link.GetAttribute("href"));
    }

    [TestMethod]
    public void AnUnknownOrHiddenRequestSaysSoWithoutDetails()
    {
        Decides(true);
        Runner.Fail<ChangeRequestViews, ChangeRequestPageDto>(new DomainException(ChangeRequestErrorCodes.NotFound, DomainErrorKind.NotFound, "No request."));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual("status", page.Find($"[data-testid={TestIds.RequestNotFound}]").GetAttribute("role"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestHeader}]"));
    }

    [TestMethod]
    public void ARequestThatFailsToLoadShowsTheErrorBarWithoutItsCause()
    {
        Decides(true);
        Runner.Fail<ChangeRequestViews, ChangeRequestPageDto>(new TimeoutException("Server=sql-test; the database did not answer."));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual("The request couldn't be loaded. Try again in a moment.", page.Find($"[data-testid={TestIds.RequestError}]").TextContent.Trim());
        Assert.DoesNotContain("Server=", page.Markup);
    }

    [TestMethod]
    public void WhileTheRequestLoadsThePageSaysSo()
    {
        Decides(true);
        var never = new TaskCompletionSource<ChangeRequestPageDto>();
        Runner.AnswerWith<ChangeRequestViews, ChangeRequestPageDto>(() => never.Task);
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual("status", page.Find($"[data-testid={TestIds.RequestLoading}]").GetAttribute("role"));
        never.SetCanceled();
    }

    [TestMethod]
    public void WithNoRequestsMyRequestsSaysHowToStartOne()
    {
        Runner.Answer<ChangeRequestDrafts, ChangeRequestListDto>(new ChangeRequestListDto([], MoreThanListed: false));
        Runner.Answer<ChangeRequestViews, RequestFormDto>(Form());
        using var context = CreateContext();

        var page = context.Render<MyRequests>();

        Assert.AreEqual("No requests yet", page.Find($"[data-testid={TestIds.MyRequestsEmpty}] h2").TextContent);
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.MyRequestsList}]"));
    }

    [TestMethod]
    public void MyRequestsListsEachRequestWithItsProjectEnvironmentAndStatus()
    {
        Runner.Answer<ChangeRequestDrafts, ChangeRequestListDto>(new ChangeRequestListDto([Page(production: true, awaitingSecond: true).Request.Summary], MoreThanListed: true));
        Runner.Answer<ChangeRequestViews, RequestFormDto>(Form(production: true));
        using var context = CreateContext();

        var page = context.Render<MyRequests>();

        var item = page.Find($"[data-testid={TestIds.RequestListItem}]");
        Assert.AreEqual($"/requests/{RequestId}", item.QuerySelector("a")!.GetAttribute("href"));
        Assert.Contains("Storage account (private) stbilling01", item.TextContent);
        Assert.Contains("Billing · dev", item.TextContent);
        Assert.Contains("1 of 2 approvals", item.TextContent);
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.MyRequestsCapped}]"));
    }

    [TestMethod]
    public void MyRequestsThatFailToLoadShowTheErrorAndNoEmptyState()
    {
        Runner.Fail<ChangeRequestDrafts, ChangeRequestListDto>(new TimeoutException("Server=sql-test"));
        using var context = CreateContext();

        var page = context.Render<MyRequests>();

        Assert.AreEqual("Your requests couldn't be loaded. Try again in a moment.", page.Find($"[data-testid={TestIds.MyRequestsError}]").TextContent.Trim());
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.MyRequestsEmpty}]"));
    }

    [TestMethod]
    public void WithNothingToDecideTheInboxSaysSoAndOpensNoRequest()
    {
        Runner.Answer<ChangeRequestApprovals, ChangeRequestListDto>(new ChangeRequestListDto([], MoreThanListed: false));
        Runner.Answer<ChangeRequestViews, RequestFormDto>(Form());
        using var context = CreateContext();

        var page = context.Render<Approvals>();

        Assert.AreEqual("Nothing waits for your decision.", page.Find($"[data-testid={TestIds.ApprovalsEmpty}]").TextContent.Trim());
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestHeader}]"));
    }

    [TestMethod]
    public void WithoutAProjectTheNewRequestFormSaysWhoToAsk()
    {
        Runner.Answer<ChangeRequestViews, RequestFormDto>(new RequestFormDto([], [], MoreThanListed: false));
        using var context = CreateContext();

        var page = context.Render<NewRequest>();

        Assert.Contains("Ask an Admin to add you to a project.", page.Find($"[data-testid={TestIds.NewRequestNoProjects}]").TextContent);
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.NewRequestForm}]"));
    }

    [TestMethod]
    public void TheProposalFillsInAsTheFormIsAnswered()
    {
        Runner.Answer<ChangeRequestViews, RequestFormDto>(Form());
        using var context = CreateContext();
        var page = context.Render<NewRequest>();
        Assert.Contains("The proposal builds here as you answer.", page.Find($"[data-testid={TestIds.NewRequestProposal}]").TextContent);

        page.Find($"[data-testid={TestIds.NewRequestProject}]").Change("1");
        page.Find($"[data-testid={TestIds.NewRequestEnvironment}]").Change("2");

        var proposal = page.Find($"[data-testid={TestIds.NewRequestProposal}]").TextContent;
        Assert.Contains("rg-billing-dev", proposal);
        Assert.Contains("Created from the form: no AI check.", proposal);
        Assert.IsFalse(page.Find($"[data-testid={TestIds.NewRequestCreate}]").HasAttribute("disabled"));
    }

    [TestMethod]
    public void EveryErrorCodeOfTheRequestServicesHasAnEnglishMessage()
    {
        var codes = new[]
            {
                typeof(ChangeRequestErrorCodes), typeof(PreviewErrorCodes), typeof(PreviewFailureCodes), typeof(DeploymentErrorCodes), typeof(BlueprintErrorCodes),
                typeof(TemplateGateCodes),
            }
            .SelectMany(type => type.GetFields(BindingFlags.Public | BindingFlags.Static).Where(field => field.IsLiteral && field.FieldType == typeof(string)))
            .Select(field => (string)field.GetRawConstantValue()!)
            .Concat([ProjectErrorCodes.EnvironmentHasChangeRequests, ProjectErrorCodes.EnvironmentHasOpenChangeRequests])
            .ToList();

        var missing = codes.Where(code => DomainErrorTranslator.Describe(code) is null).ToList();

        Assert.IsGreaterThan(50, codes.Count, "The code classes moved: the reflection found too few codes.");
        Assert.IsEmpty(missing, string.Join(", ", missing));
    }

    private void Decides(bool decides) => Runner.Answer<ChangeRequestApprovals, bool>(decides);

    private static IRenderedComponent<ContainerFragment> RenderDetail(BunitContext context)
    {
        // In a browser Fluent's script answers whether the key press belongs to the dialog; Loose mode would answer false.
        context.JSInterop.Setup<bool>("Microsoft.FluentUI.Blazor.Components.Dialog.ShouldHandleShortcut", _ => true).SetResult(true);
        return context.Render(builder =>
        {
            builder.OpenComponent<FluentDialogProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<RequestDetail>(1);
            builder.AddAttribute(2, nameof(RequestDetail.ChangeRequestId), RequestId);
            builder.CloseComponent();
        });
    }

    // Fluent renders the footer outside the dialog's own content, so its buttons are looked for in the dialog element around it.
    private static IElement FooterButton(IRenderedComponent<ContainerFragment> page, string text) =>
        page.Find(Dialogs).Closest("fluent-dialog")!.QuerySelectorAll("fluent-button").Single(button => button.TextContent.Trim() == text);

    private static BlueprintDto Blueprint() => new(
        BlueprintRegistry.StoragePrivate.Key,
        BlueprintRegistry.StoragePrivate.Version,
        "Storage account (private)",
        [EnvironmentKind.Dev, EnvironmentKind.Test, EnvironmentKind.Prod],
        [
            new BlueprintFieldDto("accountName", IsInstance: true, Choices: null, MinLength: 3, MaxLength: 24, BlueprintRegistry.LowerCaseLettersAndDigits),
            new BlueprintFieldDto("sku", IsInstance: false, ["Standard_LRS", "Standard_ZRS"], 0, 0, null),
        ]);

    private static RequestFormDto Form(bool production = false) => new(
        [new FormProjectDto(1, "billing", "Billing", [new FormEnvironmentDto(2, 1, "dev", EnvironmentKind.Dev, production, Subscription, "rg-billing-dev")])],
        [Blueprint()],
        MoreThanListed: false);

    private static ChangeRequestPageDto Page(
        bool isMine = false,
        ChangeRequestStatus status = ChangeRequestStatus.Submitted,
        bool production = false,
        bool awaitingSecond = false,
        IReadOnlyList<PreviewChangeDto>? changes = null,
        bool superseded = false,
        bool approvedLatest = false,
        bool showsDeployment = true)
    {
        var versionCount = superseded ? 2 : 1;
        var summary = new ChangeRequestSummaryDto(
            RequestId, RequestVersion, ProjectId: 1, EnvironmentId: 2, "stack-billing.e2.storage-private.stbilling01", status, RequesterUserId: 7, versionCount, Now,
            ChangeRequestOrigin.Form, awaitingSecond);
        IReadOnlyList<ChangeRequestVersionDto> versions = superseded
            ? [new(1, new string('a', 64), 7, Now, SupersededAtUtc: Now, []), new(2, LatestHash, 7, Now, null, [])]
            : [new(1, LatestHash, 7, Now, null, [])];
        var preview = new PreviewRunDto(
            1, RequestId, versionCount, LatestHash, PreviewRunStatus.Succeeded, Now, Now.AddMinutes(15), Now, Now,
            new PreviewCountsDto(Create: 1, Delete: 0, Deploy: 0, Ignore: 0, Modify: 0, NoChange: 0, Unsupported: 0, Unknown: 0), HasDelete: false, ChangesOmitted: 0,
            changes ?? [new PreviewChangeDto(PreviewChangeKind.Create, "/subscriptions/x/resourceGroups/rg-billing-dev/providers/Microsoft.Storage/storageAccounts/stbilling01")],
            FailureCode: null, AzureErrorCode: null);
        var script = new RequestScriptDto(versionCount, LatestHash, [new DeploymentFile(DeploymentScriptGenerator.BashFileName, "echo preview"), new DeploymentFile("template.json", "{}")]);
        return new ChangeRequestPageDto(
            new ChangeRequestDetailDto(summary, versions, []),
            new RequestTargetDto(1, "billing", "Billing", 2, "dev", EnvironmentKind.Dev, production, Subscription, "rg-billing-dev"),
            isMine,
            approvedLatest,
            showsDeployment,
            Blueprint(),
            "stbilling01",
            showsDeployment ? preview : null,
            showsDeployment
                ? new RequestDeploymentDto(BlueprintRegistry.StoragePrivate.Key, 1, new Dictionary<string, string?> { ["accountName"] = "stbilling01", ["sku"] = "Standard_LRS" }, script, null)
                : null,
            [new RequestHistoryEntryDto(AuditEntry.ChangeRequestCreated, isMine ? RequestActor.You : RequestActor.Requester, Now, null, null)],
            MoreHistoryThanListed: false);
    }
}
