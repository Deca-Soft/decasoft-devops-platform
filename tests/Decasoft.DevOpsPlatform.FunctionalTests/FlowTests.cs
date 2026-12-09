using System.IO.Compression;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Notifications;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Web.UI.Notifications;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.FunctionalTests;

// DOP-156 item 5: the request flow walked by the provider's people on SQL, each flow from an empty project of its own.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(Functional.EnabledVariable)]
public sealed class FlowTests : FunctionalTest
{
    private static readonly string[] Members = ["requester", "approver", "backup"];
    private static readonly string[] ScriptFiles = ["deploy.sh", "deploy.ps1", "template.json", "params.json"];

    [TestMethod]
    public async Task FlowATheAdminCreatesAProjectWithTwoEnvironmentsAndThreeMembers()
    {
        var admin = await SignInAsync("admin");

        var project = await SetUpProjectAsync(admin, "flowa", Members);

        var projectId = await Database.ScalarAsync<int>("SELECT Id FROM dbo.Projects WHERE [Key] = @key", ("@key", project.Key));
        var environments = await Database.RowsAsync(
            "SELECT Name, ResourceGroup, IsProduction FROM dbo.Environments WHERE ProjectId = @projectId ORDER BY Name", ("@projectId", projectId));
        Assert.AreEqual(
            $"dev|{project.DevGroup}|False;prod|{project.ProdGroup}|True",
            string.Join(";", environments.Select(row => string.Join("|", row))));
        var members = await Database.RowsAsync("SELECT MemberObjectId FROM dbo.ProjectMembers WHERE ProjectId = @projectId", ("@projectId", projectId));
        CollectionAssert.AreEquivalent(Members.Select(key => LocalOidcUsers.Get(key).ObjectId).ToList(), members.Select(row => (Guid)row[0]).ToList());
    }

    [TestMethod]
    public async Task FlowBTheRequesterCreatesPreviewsAndSubmitsARequest()
    {
        var project = await SetUpProjectAsync(await SignInAsync("admin"), "flowb", Members);
        var requester = await SignInAsync("requester");
        var account = $"stb{Suffix}";

        var changeRequestId = await CreateRequestAsync(requester, project, TestProject.Dev, account);
        await Expect(requester.Page.GetByTestId(TestIds.RequestChanges)).ToContainTextAsync($"storageAccounts/{account}");
        await SubmitAsync(requester, changeRequestId);

        Assert.AreEqual("Submitted", await StatusInSqlAsync(changeRequestId));
        var previews = await Database.RowsAsync("SELECT Status FROM dbo.PreviewRuns WHERE ChangeRequestId = @id AND VersionNumber = 1", ("@id", changeRequestId));
        Assert.AreEqual("Succeeded", string.Join(", ", previews.Select(row => (string)row[0])), "Exactly one preview run of v1, succeeded.");
    }

    [TestMethod]
    public async Task FlowCTheApproverApprovesOneRequestAndRejectsAnotherAndTheRequesterSeesBoth()
    {
        const string Reason = "Use Standard_ZRS for this account.";
        var project = await SetUpProjectAsync(await SignInAsync("admin"), "flowc", Members);
        var requester = await SignInAsync("requester");
        var approved = await CreateAndSubmitAsync(requester, project, TestProject.Dev, $"stca{Suffix}");
        var rejected = await CreateAndSubmitAsync(requester, project, TestProject.Dev, $"stcr{Suffix}");
        var approver = await SignInAsync("approver");

        await ApproveAsync(approver, approved);
        await RejectAsync(approver, rejected, Reason);

        await GoToAsync(requester, "/requests");
        await Expect(RequestItem(requester, $"stca{Suffix}")).ToContainTextAsync("Approved");
        await Expect(RequestItem(requester, $"stcr{Suffix}")).ToContainTextAsync("Rejected");
        await StepAsync(requester, "both-outcomes");
        await OpenRequestAsync(requester, rejected);
        await ExpectStatusAsync(requester, "Rejected");
        await Expect(requester.Page.GetByTestId(TestIds.RequestRejection)).ToContainTextAsync(Reason);
        await StepAsync(requester, "rejection-reason");
        Assert.AreEqual("Approved|Rejected", $"{await StatusInSqlAsync(approved)}|{await StatusInSqlAsync(rejected)}");
    }

    [TestMethod]
    public async Task FlowDAProductionRequestNeedsTwoApproversAndTheFirstIsNotOfferedASecondApproval()
    {
        var project = await SetUpProjectAsync(await SignInAsync("admin"), "flowd", Members);
        var changeRequestId = await CreateAndSubmitAsync(await SignInAsync("requester"), project, TestProject.Prod, $"std{Suffix}");
        var approver = await SignInAsync("approver");

        await ApproveAsync(approver, changeRequestId, statusAfter: "1 of 2 approvals");
        await Expect(approver.Page.GetByTestId(TestIds.RequestApprovals)).ToContainTextAsync("1 of 2 approvals");
        await approver.Page.ReloadAsync();
        await ExpectStatusAsync(approver, "1 of 2 approvals");
        await AssertStaysAbsentAsync(approver.Page.GetByTestId(TestIds.RequestApprove), TimeSpan.FromSeconds(1));
        await StepAsync(approver, "no-second-approval");
        var backup = await SignInAsync("backup");
        await ApproveAsync(backup, changeRequestId);
        await Expect(backup.Page.GetByTestId(TestIds.RequestApprovals)).ToContainTextAsync("2 of 2 approvals");
        await StepAsync(backup, "two-of-two");

        var approvals = await Database.RowsAsync(
            "SELECT d.ApproverUserId FROM dbo.ChangeRequestDecisions d JOIN dbo.ChangeRequests r ON r.Id = d.ChangeRequestId "
            + "WHERE d.ChangeRequestId = @id AND d.VersionNumber = r.VersionCount AND d.Outcome = 'Approved'",
            ("@id", changeRequestId));
        CollectionAssert.AreEquivalent(
            new[] { await Database.UserIdAsync(LocalOidcUsers.Get("approver").ObjectId), await Database.UserIdAsync(LocalOidcUsers.Get("backup").ObjectId) },
            approvals.Select(row => (int)row[0]).ToArray());
        Assert.AreEqual("Approved", await StatusInSqlAsync(changeRequestId));
    }

    [TestMethod]
    public async Task FlowEAnApproverWhoAuthoredARequestIsNotOfferedItsApproval()
    {
        var project = await SetUpProjectAsync(await SignInAsync("admin"), "flowe", Members);
        var approver = await SignInAsync("approver");
        var changeRequestId = await CreateAndSubmitAsync(approver, project, TestProject.Dev, $"ste{Suffix}");

        await AssertStaysAbsentAsync(approver.Page.GetByTestId(TestIds.RequestApprove), TimeSpan.FromSeconds(1));
        await StepAsync(approver, "own-request-no-approval");
        var backup = await SignInAsync("backup");
        await OpenRequestAsync(backup, changeRequestId);
        await Expect(backup.Page.GetByTestId(TestIds.RequestApprove)).ToBeVisibleAsync();
        await StepAsync(backup, "offered-to-another-approver");

        Assert.AreEqual(0, await Database.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.ChangeRequestDecisions WHERE ChangeRequestId = @id", ("@id", changeRequestId)));
    }

    [TestMethod]
    public async Task FlowFTheRequesterDownloadsTheApprovedRequestsScriptsMarksItAsRunAndTheStackTakesANewRequest()
    {
        var project = await SetUpProjectAsync(await SignInAsync("admin"), "flowf", Members);
        var requester = await SignInAsync("requester");
        var account = $"stf{Suffix}";
        var changeRequestId = await CreateAndSubmitAsync(requester, project, TestProject.Dev, account);
        await ApproveAsync(await SignInAsync("approver"), changeRequestId);

        var (name, path) = await DownloadAsync(requester, changeRequestId);

        Assert.AreEqual($"CR-{changeRequestId}-v1-scripts.zip", name);
        using (var zip = ZipFile.OpenRead(path))
        {
            CollectionAssert.AreEquivalent(ScriptFiles, zip.Entries.Select(entry => entry.FullName).ToArray());
        }

        var downloads = await Database.RowsAsync(
            "SELECT ActorUserId FROM dbo.AuditEntries WHERE Action = @action AND ChangeRequestId = @id",
            ("@action", AuditEntry.ChangeRequestScriptDownloaded),
            ("@id", changeRequestId));
        CollectionAssert.AreEqual(
            new[] { await Database.UserIdAsync(LocalOidcUsers.Get("requester").ObjectId) },
            downloads.Select(row => (int?)(int)row[0]).ToArray(),
            "Exactly one download audited, by the requester.");

        await MarkRunAsync(requester, changeRequestId);
        Assert.AreEqual("Verified", await WaitForVerificationAsync(requester, changeRequestId), "The scripted what-if finds no difference.");
        await ExpectStatusAsync(requester, "Verified");
        await Expect(requester.Page.GetByTestId(TestIds.RequestVerification)).ToContainTextAsync("Verified: Azure holds what v1 deploys.");
        var requesterId = await Database.UserIdAsync(LocalOidcUsers.Get("requester").ObjectId);
        Assert.AreEqual(
            $"Verified|1|1|{requesterId}",
            await Database.ScalarAsync<string>(
                "SELECT CONCAT(v.Status, '|', v.VersionNumber, '|', v.Attempt, '|', a.ActorUserId) FROM dbo.RunVerifications v "
                + "JOIN dbo.AuditEntries a ON a.ChangeRequestId = v.ChangeRequestId AND a.Action = @action WHERE v.ChangeRequestId = @id",
                ("@action", AuditEntry.ChangeRequestVerified),
                ("@id", changeRequestId)),
            "One verification, Verified, for version 1's first run, and one verified entry recorded for the requester who marked it.");
        Assert.AreEqual(
            $"Verified|1|{requesterId}|1",
            await Database.ScalarAsync<string>(
                "SELECT CONCAT(r.Status, '|', (SELECT COUNT(*) FROM dbo.ChangeRequestRuns WHERE ChangeRequestId = r.Id), '|', "
                + "(SELECT MIN(MarkedByUserId) FROM dbo.ChangeRequestRuns WHERE ChangeRequestId = r.Id), '|', "
                + "(SELECT COUNT(*) FROM dbo.AuditEntries WHERE Action = @action AND ChangeRequestId = r.Id AND ActorUserId = @user)) FROM dbo.ChangeRequests r WHERE r.Id = @id",
                ("@action", AuditEntry.ChangeRequestMarkedRun),
                ("@id", changeRequestId),
                ("@user", requesterId!.Value)),
            "Status Verified, one run marked by the requester and one marked-run entry by the requester.");

        var next = await CreateRequestAsync(requester, project, TestProject.Dev, account);
        Assert.AreEqual(
            "Draft",
            await Database.ScalarAsync<string>("SELECT Status FROM dbo.ChangeRequests WHERE Id = @id", ("@id", next)),
            "Once the request is verified, its stack takes a new request.");
    }

    // DOP-192: the first check after the run finds a difference; the requester retries the same version and runs it again.
    [TestMethod]
    public async Task FlowHTheRequesterRetriesAFailedRunAndTheSecondAttemptIsVerified()
    {
        var project = await SetUpProjectAsync(await SignInAsync("admin"), "flowh", Members);
        var requester = await SignInAsync("requester");
        var changeRequestId = await CreateAndSubmitAsync(requester, project, TestProject.Dev, ScriptedPreviews.DiffersOnceAccount);
        await ApproveAsync(await SignInAsync("approver"), changeRequestId);

        await MarkRunAsync(requester, changeRequestId);
        Assert.AreEqual("Differences", await WaitForVerificationAsync(requester, changeRequestId), "The scripted what-if finds a difference the first time.");
        await ExpectStatusAsync(requester, "Failed");
        await requester.Page.GetByTestId(TestIds.RequestRetry).ClickAsync();
        await ConfirmRequestDialogAsync(requester, "Retry");
        await ExpectStatusAsync(requester, "Approved");
        await StepAsync(requester, "retried");
        await MarkRunAsync(requester, changeRequestId);

        Assert.AreEqual("Verified", await WaitForVerificationAsync(requester, changeRequestId), "The scripted what-if finds no difference the second time.");
        await ExpectStatusAsync(requester, "Verified");
        Assert.AreEqual(
            "Verified|1:1,1:2|1",
            await Database.ScalarAsync<string>(
                "SELECT CONCAT(r.Status, '|', (SELECT STRING_AGG(CONCAT(VersionNumber, ':', Attempt), ',') WITHIN GROUP (ORDER BY Attempt) FROM dbo.ChangeRequestRuns "
                + "WHERE ChangeRequestId = r.Id AND MarkedAtUtc IS NOT NULL), '|', "
                + "(SELECT COUNT(*) FROM dbo.AuditEntries WHERE Action = @action AND ChangeRequestId = r.Id)) FROM dbo.ChangeRequests r WHERE r.Id = @id",
                ("@action", AuditEntry.ChangeRequestRetried),
                ("@id", changeRequestId)),
            "Status Verified, two attempts of version 1 both marked as run, and one retry recorded.");
    }

    // DOP-193: the requester runs an approved request from the Execution page, which moves it to Verified by push once checked.
    [TestMethod]
    public async Task FlowITheRequesterMarksARequestAsRunOnTheExecutionPageAndFindsItUnderVerified()
    {
        var project = await SetUpProjectAsync(await SignInAsync("admin"), "flowi", Members);
        var requester = await SignInAsync("requester");
        var changeRequestId = await CreateAndSubmitAsync(requester, project, TestProject.Dev, $"sti{Suffix}");
        await ApproveAsync(await SignInAsync("approver"), changeRequestId);

        await GoToAsync(requester, "/execution");
        var ready = ExecutionItem(requester, TestIds.ExecutionReady, changeRequestId);
        await Expect(ready).ToHaveCountAsync(1);
        await StepAsync(requester, "execution-ready");
        await ready.GetByRole(AriaRole.Link).ClickAsync();
        await ExpectStatusAsync(requester, "Approved");
        var navigations = CountNavigations(requester.Page);
        await requester.Page.GetByTestId(TestIds.RequestMarkRun).ClickAsync();
        await ConfirmRequestDialogAsync(requester, "Mark as run");

        // The scripted what-if finds no difference; the job is woken at once and the lists hear its result. The open request may
        // hear it under the closing dialog and offer its reload instead (DOP-191), so only the lists are checked here.
        await Expect(ExecutionItem(requester, TestIds.ExecutionVerified, changeRequestId)).ToHaveCountAsync(1, new() { Timeout = 120_000 });
        await Expect(ExecutionItem(requester, TestIds.ExecutionReady, changeRequestId)).ToHaveCountAsync(0);
        Assert.AreEqual(0, navigations(), "The lists changed by a push, not by a reload or a navigation.");
        await StepAsync(requester, "execution-verified");
        Assert.AreEqual("Verified", await StatusInSqlAsync(changeRequestId));
    }

    [TestMethod]
    public async Task FlowGTheBellAndTheRequestPageChangeByPushWithNoReloadOrNavigation()
    {
        var project = await SetUpProjectAsync(await SignInAsync("admin"), "flowg", Members);
        var approver = await SignInAsync("approver");
        await GoToAsync(approver, "/approvals");
        var requester = await SignInAsync("requester");
        var changeRequestId = await CreateRequestAsync(requester, project, TestProject.Dev, $"stg{Suffix}");
        // Counted, not assumed zero: an approver is told of every project's requests, other tests' on this class's database too.
        var approverUnread = await UnreadAsync(approver);
        var approverNavigations = CountNavigations(approver.Page);

        await requester.Page.GetByTestId(TestIds.RequestSubmit).ClickAsync();
        await ExpectStatusAsync(requester, "Awaiting approval");

        await Expect(approver.Page.GetByTestId(TestIds.NotificationBell)).ToHaveAttributeAsync("aria-label", BellLabel(approverUnread + 1));
        Assert.AreEqual(0, approverNavigations(), "The approver's bell changed by a reload or a navigation, not by a push.");
        await StepAsync(approver, "bell-after-submit");

        await OpenRequestAsync(requester, changeRequestId);
        var requesterUnread = await UnreadAsync(requester);
        var requesterNavigations = CountNavigations(requester.Page);
        await ApproveAsync(approver, changeRequestId);

        await ExpectStatusAsync(requester, "Approved");
        await Expect(requester.Page.GetByTestId(TestIds.NotificationBell)).ToHaveAttributeAsync("aria-label", BellLabel(requesterUnread + 1));
        Assert.AreEqual(0, requesterNavigations(), "The requester's page changed by a reload or a navigation, not by a push.");
        await StepAsync(requester, "approved-by-push");
    }

    private static string BellLabel(int unread) => NotificationText.BellLabel(new NotificationBadgeDto(0, unread, MoreThanCounted: false), unavailable: false);

    /// <summary>The bell's unread count once it has been read.</summary>
    private static async Task<int> UnreadAsync(Person person)
    {
        var bell = person.Page.GetByTestId(TestIds.NotificationBell);
        await Expect(bell).ToHaveAttributeAsync("aria-label", new Regex("unread"));
        var label = await bell.GetAttributeAsync("aria-label");
        return Enumerable.Range(0, Notification.BadgeMaxCount + 1).First(unread => BellLabel(unread) == label);
    }

    private static ILocator RequestItem(Person person, string account) =>
        person.Page.GetByTestId(TestIds.RequestListItem).Filter(new() { HasText = account });

    private static ILocator ExecutionItem(Person person, string group, int changeRequestId) =>
        person.Page.GetByTestId(group).GetByTestId(TestIds.RequestListItem).Filter(new() { HasTextRegex = new Regex($@"\bCR-{changeRequestId} ·") });

    /// <summary>Counts the page's navigations from now on, same-document ones included.</summary>
    private static Func<int> CountNavigations(IPage page)
    {
        var count = 0;
        page.FrameNavigated += (_, frame) =>
        {
            if (frame == page.MainFrame)
            {
                Interlocked.Increment(ref count);
            }
        };
        return () => Volatile.Read(ref count);
    }

    private Task<string> StatusInSqlAsync(int changeRequestId) =>
        Database.ScalarAsync<string>("SELECT Status FROM dbo.ChangeRequests WHERE Id = @id", ("@id", changeRequestId));
}
