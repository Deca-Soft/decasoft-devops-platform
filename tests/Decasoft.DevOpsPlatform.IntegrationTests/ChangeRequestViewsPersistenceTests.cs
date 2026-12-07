using Decasoft.DevOpsPlatform.Application.Projects;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Microsoft.Extensions.DependencyInjection;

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
    public async Task APreparedDownloadWritesOneAuditRowAndItsTokenHandsOutTheApprovedScriptsOnce()
    {
        var requestId = await SubmittedAsync();
        await DecideAsync(_approverId, requestId, Guid.NewGuid(), approve: true);
        var approved = (await DetailAsync(requestId)).Versions[^1];
        var before = await AuditCountAsync();

        var token = await AsAsync<ChangeRequestDownloads, string>(
            _requesterId, [AppRoles.Requester], s => s.PrepareDownloadAsync(requestId, approved.Number, approved.BundleHash, TestContext.CancellationToken));
        var download = await AsAsync<ChangeRequestDownloads, RequestDownloadDto>(_requesterId, [AppRoles.Requester], s => s.DownloadAsync(requestId, token, TestContext.CancellationToken));
        var reused = await CodeAsync(() => AsAsync<ChangeRequestDownloads, RequestDownloadDto>(_requesterId, [AppRoles.Requester], s => s.DownloadAsync(requestId, token, TestContext.CancellationToken)));

        var ledger = await LedgerAsync();
        Assert.HasCount(before + 1, ledger);
        Assert.AreEqual(
            $"{AuditEntry.ChangeRequestScriptDownloaded}|{_requesterId}|{requestId}|{approved.Number}|{approved.BundleHash}",
            $"{ledger[^1].Action}|{ledger[^1].ActorUserId}|{ledger[^1].ChangeRequestId}|{ledger[^1].ChangeRequestVersion}|{ledger[^1].BundleHash}");
        Assert.AreEqual($"{approved.BundleHash}|4", $"{download.BundleHash}|{download.Files.Count}");
        Assert.AreEqual(ChangeRequestErrorCodes.DownloadTokenInvalid, reused);
    }

    [TestMethod]
    public async Task AnOutsidersDownloadReadsAsNotFoundAndWritesNoRow()
    {
        var requestId = await SubmittedAsync();
        await DecideAsync(_approverId, requestId, Guid.NewGuid(), approve: true);
        var approved = (await DetailAsync(requestId)).Versions[^1];
        var before = await AuditCountAsync();

        var code = await CodeAsync(() => AsAsync<ChangeRequestDownloads, string>(
            _outsiderId, [AppRoles.Requester], s => s.PrepareDownloadAsync(requestId, approved.Number, approved.BundleHash, TestContext.CancellationToken)));

        Assert.AreEqual(ChangeRequestErrorCodes.NotFound, code);
        Assert.AreEqual(before, await AuditCountAsync());
    }

    [TestMethod]
    public async Task TheHistoryReadsTheNewestEntriesSoALateRejectionAndItsReasonShow()
    {
        var requestId = await SubmittedAsync();
        var version = (await DetailAsync(requestId)).Versions[^1];
        // One save per entry, as the services write them: EF sends a batch of inserts as a MERGE, which the append-only ledger refuses.
        await AsUserAsync(_approverId, [AppRoles.Approver], async services =>
        {
            var audit = services.GetRequiredService<IAuditEntryRepository>();
            var unitOfWork = services.GetRequiredService<IUnitOfWork>();
            for (var entry = 0; entry < AuditEntry.RequestHistoryMaxCount; entry++)
            {
                audit.Add(AuditEntry.ScriptDownloaded(Guid.NewGuid(), _approverId, requestId, version.Number, version.BundleHash, _time.GetUtcNow()));
                await unitOfWork.SaveAsync(TestContext.CancellationToken);
            }
        });
        await DecideAsync(_approverId, requestId, Guid.NewGuid(), approve: false);

        var page = await AsAsync<ChangeRequestViews, ChangeRequestPageDto>(_requesterId, [AppRoles.Requester], s => s.GetPageAsync(requestId, TestContext.CancellationToken));

        Assert.AreEqual($"{AuditEntry.RequestHistoryMaxCount}|True", $"{page.History.Count}|{page.MoreHistoryThanListed}");
        Assert.AreEqual($"{AuditEntry.ChangeRequestRejected}|Use Standard_ZRS.", $"{page.History[^1].Action}|{page.History[^1].Reason}");
        Assert.AreEqual(AuditEntry.ChangeRequestScriptDownloaded, page.History[0].Action, "The created, version and submitted entries are the oldest, left out.");
    }

    [TestMethod]
    public async Task AListIsNamedWithTheEnvironmentsTheReadersScopeSeesOnly()
    {
        var paymentsId = await AsAsync<ProjectAdministration, int>(_adminId, [AppRoles.Admin], s => s.CreateProjectAsync(new(Guid.NewGuid(), "payments", "Payments"), TestContext.CancellationToken));
        var paymentsProd = await AsAsync<ProjectAdministration, int>(_adminId, [AppRoles.Admin], s => s.AddEnvironmentAsync(
            new(Guid.NewGuid(), paymentsId, 0, "prod", Subscription, "rg-payments-prod", EnvironmentKind.Prod, IsProduction: true), TestContext.CancellationToken));
        int[] asked = [_environmentId, paymentsProd, 999_999];

        var requester = await AsAsync<ChangeRequestViews, RequestListNamesDto>(_requesterId, [AppRoles.Requester], s => s.GetListNamesAsync(asked, TestContext.CancellationToken));
        var approver = await AsAsync<ChangeRequestViews, RequestListNamesDto>(_approverId, [AppRoles.Approver], s => s.GetListNamesAsync(asked, TestContext.CancellationToken));
        var viewer = await AsAsync<ChangeRequestViews, RequestListNamesDto>(_outsiderId, [AppRoles.Viewer], s => s.GetListNamesAsync(asked, TestContext.CancellationToken));

        Assert.AreEqual("Billing·dev·False", string.Join(';', requester.Environments.Select(e => $"{e.ProjectName}·{e.Name}·{e.IsProduction}")));
        Assert.AreEqual("Billing·dev·False;Payments·prod·True", string.Join(';', approver.Environments.Select(e => $"{e.ProjectName}·{e.Name}·{e.IsProduction}")));
        Assert.IsEmpty(viewer.Environments);
    }
}
