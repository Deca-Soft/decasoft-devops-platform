using Decasoft.DevOpsPlatform.Application.Projects;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// The request pages' reads and the scripts download over SQL (DOP-101).
public sealed partial class ChangeRequestServicePersistenceTests
{
    [TestMethod]
    public async Task TheRequestPageReadsItsTargetScriptsAndHistoryWithTheRejectionReason()
    {
        var requestId = await SubmittedAsync();
        await DecideAsync(_approverId, requestId, Guid.NewGuid(), approve: false);

        var page = await AsAsync<ChangeRequestViews, ChangeRequestPageDto>(_requesterId, [AppRoles.Requester], s => s.GetPageAsync(requestId, TestContext.CancellationToken));

        Assert.AreEqual("billing|Billing|dev|rg-billing-dev", $"{page.Target!.ProjectKey}|{page.Target.ProjectName}|{page.Target.EnvironmentName}|{page.Target.ResourceGroup}");
        Assert.AreEqual(
            string.Join(',', AuditEntry.ChangeRequestCreated, AuditEntry.ChangeRequestVersionAdded, AuditEntry.ChangeRequestSubmitted, AuditEntry.ChangeRequestRejected),
            string.Join(',', page.History.Select(entry => entry.Action)));
        Assert.AreEqual($"Use Standard_ZRS.|{RequestActor.Other}", $"{page.History[^1].Reason}|{page.History[^1].Actor}");
        Assert.AreEqual(page.Request.Versions[^1].BundleHash, page.Deployment!.Script!.BundleHash);
        Assert.AreEqual("stbilling01", page.InstanceName);
    }

    [TestMethod]
    public async Task TheFormListsARequesterOnlyTheProjectsTheyAreAMemberOfAndAnApproverEveryProject()
    {
        var paymentsId = await AsAsync<ProjectAdministration, int>(_adminId, [AppRoles.Admin], s => s.CreateProjectAsync(new(Guid.NewGuid(), "payments", "Payments"), TestContext.CancellationToken));
        await AsAsync<ProjectAdministration, int>(_adminId, [AppRoles.Admin], s => s.AddEnvironmentAsync(
            new(Guid.NewGuid(), paymentsId, 0, "prod", Subscription, "rg-payments-prod", EnvironmentKind.Prod, IsProduction: true), TestContext.CancellationToken));

        var requester = await AsAsync<ChangeRequestViews, RequestFormDto>(_requesterId, [AppRoles.Requester], s => s.GetFormAsync(TestContext.CancellationToken));
        var approver = await AsAsync<ChangeRequestViews, RequestFormDto>(_approverId, [AppRoles.Approver], s => s.GetFormAsync(TestContext.CancellationToken));

        Assert.AreEqual("Billing:dev", string.Join(';', requester.Projects.Select(p => $"{p.Name}:{string.Join(',', p.Environments.Select(e => e.Name))}")));
        Assert.AreEqual("Billing:dev;Payments:prod", string.Join(';', approver.Projects.Select(p => $"{p.Name}:{string.Join(',', p.Environments.Select(e => e.Name))}")));
    }

    [TestMethod]
    public async Task ADownloadRepeatedWithItsKeyWritesOneAuditRow()
    {
        var requestId = await SubmittedAsync();
        var key = Guid.NewGuid();
        var before = await AuditCountAsync();

        var first = await AsAsync<ChangeRequestViews, RequestDownloadDto>(_approverId, [AppRoles.Approver], s => s.DownloadAsync(requestId, key, TestContext.CancellationToken));
        var again = await AsAsync<ChangeRequestViews, RequestDownloadDto>(_approverId, [AppRoles.Approver], s => s.DownloadAsync(requestId, key, TestContext.CancellationToken));

        var ledger = await LedgerAsync();
        Assert.HasCount(before + 1, ledger);
        Assert.AreEqual($"{AuditEntry.ChangeRequestScriptDownloaded}|{key}|{_approverId}|{requestId}|1", $"{ledger[^1].Action}|{ledger[^1].CreationKey}|{ledger[^1].ActorUserId}|{ledger[^1].ChangeRequestId}|{ledger[^1].ChangeRequestVersion}");
        Assert.AreEqual(first.BundleHash, again.BundleHash);
    }

    [TestMethod]
    public async Task AnOutsidersDownloadReadsAsNotFoundAndWritesNoRow()
    {
        var requestId = await SubmittedAsync();
        var before = await AuditCountAsync();

        var code = await CodeAsync(() => AsAsync<ChangeRequestViews, RequestDownloadDto>(_outsiderId, [AppRoles.Requester], s => s.DownloadAsync(requestId, Guid.NewGuid(), TestContext.CancellationToken)));

        Assert.AreEqual(ChangeRequestErrorCodes.NotFound, code);
        Assert.AreEqual(before, await AuditCountAsync());
    }
}
