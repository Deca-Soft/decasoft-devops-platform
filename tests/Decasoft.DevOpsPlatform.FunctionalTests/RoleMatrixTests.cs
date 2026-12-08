using System.Globalization;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Projects;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.FunctionalTests;

// DOP-156 item 6: for each role, what the pages offer against AuthorizationTable, and whether what is offered can be finished.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(Functional.EnabledVariable)]
public sealed partial class RoleMatrixTests : FunctionalTest
{
    public const string Roleless = "no role";

    private static readonly TimeSpan AbsenceWatch = TimeSpan.FromSeconds(1);

    public static IEnumerable<object[]> Roles => [.. AppRoles.All.Select(role => new object[] { role }), [Roleless]];

    [TestMethod]
    [DynamicData(nameof(Roles))]
    public async Task EachRoleIsOfferedWhatTheTableAllowsAndFinishesWhatItIsOffered(string role)
    {
        var user = (role == Roleless ? LocalOidcUsers.All.FirstOrDefault(u => u.Roles.Count == 0) : LocalOidcUsers.WithOnly(role))
            ?? throw new AssertFailedException($"tools/LocalOidc has no user holding only '{role}': the matrix can't sign that role in.");
        var run = await SetUpMatrixAsync(user);
        run.Failures.AddRange(AuthorizationTable.Rows.Keys
            .Where(action => !RoleMatrix.EntryPoints.ContainsKey(action) && !RoleMatrix.NoEntryPoint.ContainsKey(action))
            .Select(action => $"{action} is in AuthorizationTable.Rows but not in the matrix's entry-point map (RoleMatrix.EntryPoints or NoEntryPoint)."));

        await CheckEntryPointsAsync(run, EntryOn.Page, EntryOn.OthersRequest);
        await FinishOfferedAsync(run, EntryOn.Page, EntryOn.OthersRequest);
        await TakeOwnRequestThroughAsync(run);
        await CheckEntryPointsAsync(run, EntryOn.OwnRequest, EntryOn.OwnApprovedRequest);
        await FinishOfferedAsync(run, EntryOn.OwnRequest, EntryOn.OwnApprovedRequest);

        Assert.IsEmpty(run.Failures, $"{run.Role}:{Environment.NewLine}{string.Join(Environment.NewLine, run.Failures)}");
    }

    /// <summary>Signs in the Admin and the person, makes the project, and has another person submit a request on it.</summary>
    private async Task<MatrixRun> SetUpMatrixAsync(LocalOidcUser user)
    {
        var admin = await SignInAsync("admin");
        // Every provider user with a member-scoped role is a member, so the request scope of each role is what decides.
        string[] members = [.. LocalOidcUsers.All.Where(u => u.Roles.Count > 0 && !u.Roles.Contains(AppRoles.Admin)).Select(u => u.Key)];
        var project = await SetUpProjectAsync(admin, "matrix", members);
        var otherKey = user.Key == "requester" ? "backup" : "requester";
        var other = await SignInAsync(otherKey);
        var othersRequest = await CreateAndSubmitAsync(other, project, TestProject.Dev, $"sto{Suffix}");
        var person = user.Key == "admin" ? admin : await SignInAsync(user.Key);
        await StepAsync(person, "signed-in");
        return new MatrixRun(user, person, project, othersRequest, await Database.UserIdAsync(user.ObjectId));
    }

    private async Task CheckEntryPointsAsync(MatrixRun run, params IReadOnlyList<EntryOn> on)
    {
        foreach (var action in AuthorizationTable.Rows.Keys.Order())
        {
            if (RoleMatrix.EntryPoints.TryGetValue(action, out var entry) && on.Contains(entry.On))
            {
                await CheckEntryPointAsync(run, action, entry);
            }
        }
    }

    private async Task CheckEntryPointAsync(MatrixRun run, AppAction action, EntryPoint entry)
    {
        var expected = RoleMatrix.Offered(action, entry, run.User.Roles);
        var request = RequestFor(run, entry.On);
        if (entry.On != EntryOn.Page && request is null)
        {
            if (expected)
            {
                run.Failures.Add($"{action}: offered by the table, but there is no request of its own to check it on (see the New request journey above).");
            }

            return;
        }

        var before = expected ? null : await Database.RowCountsAsync();
        var path = entry.Path ?? RequestPath(request!.Value);
        await GoToAsync(run.Person, path);
        var offered = await ObserveAsync(run.Person.Page.GetByTestId(entry.TestId), expected);
        await StepAsync(run.Person, $"{action}-{(offered ? "offered" : "not-offered")}");
        if (offered)
        {
            run.Offered.Add(action);
        }

        if (offered != expected)
        {
            var why = !RoleMatrix.Allows(action, run.User.Roles) ? "AuthorizationTable refuses it"
                : expected ? "AuthorizationTable allows it"
                : "AuthorizationTable allows it, but the role sees no request";
            run.Failures.Add($"{action}: {why}, yet {entry.TestId} at {path} is {(offered ? "offered" : "not offered")}.");
            return;
        }

        if (expected)
        {
            return;
        }

        if (entry.DirectPath is { } direct)
        {
            var directPath = direct.Replace("{request}", (request ?? run.OthersRequest).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            // A page answers access denied or "Request not found"; an endpoint answers 403 or 404, shown as the host's not-found page.
            var response = await GoToAsync(run.Person, directPath);
            var refusal = run.Person.Page.GetByTestId(TestIds.AccessDeniedTitle).Or(run.Person.Page.GetByTestId(TestIds.RequestNotFound));
            if (response?.Status is not (403 or 404) && await Attempt(() => Expect(refusal.First).ToBeVisibleAsync()) is { } problem)
            {
                run.Failures.Add($"{action}: refused, but opening {directPath} directly answers {response?.Status} with neither access denied nor not found ({problem}).");
            }

            await StepAsync(run.Person, $"{action}-direct");
        }

        var after = await Database.RowCountsAsync();
        foreach (var (table, count) in after.Where(pair => before![pair.Key] != pair.Value))
        {
            run.Failures.Add($"{action}: refused, and the person only viewed pages, yet {table} went from {before![table]} to {count} rows.");
        }
    }

    /// <summary>A refused entry is watched for a while once the page is ready: drawn a moment later, it still counts as offered.</summary>
    private static async Task<bool> ObserveAsync(ILocator entry, bool expected)
    {
        if (expected)
        {
            return await Attempt(() => entry.First.WaitForAsync(new() { State = WaitForSelectorState.Visible })) is null;
        }

        var page = entry.Page;
        var ready = new[]
        {
            TestIds.AccessDeniedTitle, TestIds.RequestNotFound, TestIds.RequestTitle, TestIds.ProjectsTitle, TestIds.MyRequestsTitle, TestIds.NewRequestTitle,
            TestIds.InventoryTitle,
        }.Select(page.GetByTestId).Aggregate((all, next) => all.Or(next));
        await Expect(entry.Or(ready).First).ToBeAttachedAsync();
        return await Attempt(() => entry.First.WaitForAsync(new() { State = WaitForSelectorState.Attached, Timeout = (float)AbsenceWatch.TotalMilliseconds })) is null;
    }

    /// <summary>
    /// The writes and dialogs offered as the table allows, each finished and found in SQL where it writes a row. The reads are
    /// finished by being shown, and the inventory's actions stop at the entry point.
    /// </summary>
    private async Task FinishOfferedAsync(MatrixRun run, params IReadOnlyList<EntryOn> on)
    {
        foreach (var action in run.Offered.Where(action => on.Contains(RoleMatrix.EntryPoints[action].On)).ToList())
        {
            var entry = RoleMatrix.EntryPoints[action];
            if (entry.EntryOnly || !RoleMatrix.Offered(action, entry, run.User.Roles))
            {
                continue;
            }

            var problem = action switch
            {
                AppAction.ReadProjects or AppAction.ReadRequests or AppAction.ReadAnyRequestPreview or AppAction.ReadPreviews => null,
                AppAction.ManageProjects => await Attempt(() => CreateExtraProjectAsync(run)),
                AppAction.SearchPeople => await Attempt(() => SearchPeopleAsync(run)),
                AppAction.ListAzureScopes => await Attempt(() => ListScopesAsync(run)),
                AppAction.ApproveRequest => await Attempt(() => ApproveOthersRequestAsync(run)),
                // Finished by the New request journey.
                AppAction.DraftRequest or AppAction.RequestPreview => null,
                AppAction.DownloadRequestScripts => await Attempt(() => DownloadOwnAsync(run)),
                AppAction.MarkRequestRun => await Attempt(() => MarkOwnRunAsync(run)),
                _ => $"the matrix has no way to finish {action}",
            };
            if (problem is not null)
            {
                run.Failures.Add($"{action}: offered, but not finished: {problem}");
            }
        }
    }

    /// <summary>
    /// The journey the table alone can't check: a role offered New request takes a request through its preview to "Awaiting
    /// approval"; another approver approves it; offered Download, the role gets the file.
    /// </summary>
    private async Task TakeOwnRequestThroughAsync(MatrixRun run)
    {
        if (!run.Offered.Contains(AppAction.DraftRequest))
        {
            await ApproveIfOpenAsync(run, run.OthersRequest);
            return;
        }

        var account = $"stm{Suffix}";
        int? own = null;
        var journey = await Attempt(async () =>
        {
            own = await CreateRequestAsync(run.Person, run.Project, TestProject.Dev, account);
            await SubmitAsync(run.Person, own.Value);
        });
        if (journey is not null)
        {
            run.Failures.Add($"{AppAction.DraftRequest} and {AppAction.RequestPreview}: offered New request, but the request did not go through its preview to Awaiting approval: {journey}{await PageErrorsAsync(run.Person)}");
            return;
        }

        run.OwnRequest = own;
        if (await Database.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.ChangeRequests WHERE Id = @id AND RequesterUserId = @user AND Status = 'Submitted'", ("@id", own!.Value), ("@user", run.UserId)) != 1)
        {
            run.Failures.Add($"{AppAction.DraftRequest}: no submitted ChangeRequests row by the role for CR-{own}.");
        }

        if (await Database.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.PreviewRuns WHERE ChangeRequestId = @id AND RequestedByUserId = @user AND Status = 'Succeeded'", ("@id", own.Value), ("@user", run.UserId)) != 1)
        {
            run.Failures.Add($"{AppAction.RequestPreview}: not exactly one succeeded PreviewRuns row by the role for CR-{own}.");
        }

        var decider = await AsAsync(run.User.Key == "approver" ? "backup" : "approver");
        await ApproveAsync(decider, own.Value);
        await ApproveIfOpenAsync(run, run.OthersRequest);
    }

    private async Task CreateExtraProjectAsync(MatrixRun run)
    {
        var key = $"extra-{Suffix}";
        var page = run.Person.Page;
        await GoToAsync(run.Person, "/projects");
        await page.GetByTestId(TestIds.ProjectsNew).ClickAsync();
        var dialog = ProjectsDialog(page);
        await Expect(FieldInput(dialog, ProjectField.Name)).ToBeFocusedAsync();
        await FieldInput(dialog, ProjectField.Name).FillAsync(key);
        await FieldInput(dialog, ProjectField.Name).BlurAsync();
        await Expect(FieldInput(dialog, ProjectField.Key)).ToHaveAttributeAsync("placeholder", key);
        await Expect(FieldInput(dialog, ProjectField.Key)).ToHaveValueAsync(string.Empty);
        await FooterButton(dialog, "Create project").ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        await StepAsync(run.Person, "ManageProjects-finished");
        Assert.AreEqual(1, await Database.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Projects WHERE [Key] = @key AND CreatedByUserId = @user", ("@key", key), ("@user", run.UserId)), "No Projects row by the role.");
    }

    private async Task SearchPeopleAsync(MatrixRun run)
    {
        var page = run.Person.Page;
        await GoToAsync(run.Person, "/projects");
        await ProjectCard(page, run.Project.Name).GetByTestId(TestIds.ProjectAddMember).ClickAsync();
        var dialog = ProjectsDialog(page);
        await dialog.GetByTestId(TestIds.MemberSearch).FillAsync("Local");
        await Expect(dialog.GetByTestId(TestIds.MemberOptions).GetByRole(AriaRole.Option)).ToHaveCountAsync(LocalOidcUsers.All.Count);
        await StepAsync(run.Person, "SearchPeople-finished");
        await FooterButton(dialog, "Cancel").ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
    }

    private async Task ListScopesAsync(MatrixRun run)
    {
        var page = run.Person.Page;
        await GoToAsync(run.Person, "/projects");
        await ProjectCard(page, run.Project.Name).GetByTestId(TestIds.ProjectAddEnvironment).ClickAsync();
        var dialog = ProjectsDialog(page);
        await WaitForScopeListsAsync(dialog);
        await FieldInput(dialog, ProjectField.Subscription).ClickAsync();
        await Expect(dialog.GetByTestId(TestIds.FieldOptions).GetByRole(AriaRole.Option)).ToHaveCountAsync(FixedScopes.Subscriptions.Count);
        await StepAsync(run.Person, "ListAzureScopes-finished");
        await FooterButton(dialog, "Cancel").ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
    }

    private async Task ApproveOthersRequestAsync(MatrixRun run)
    {
        await ApproveAsync(run.Person, run.OthersRequest);
        Assert.AreEqual(
            1,
            await Database.ScalarAsync<int>(
                "SELECT COUNT(*) FROM dbo.ChangeRequestDecisions WHERE ChangeRequestId = @id AND ApproverUserId = @user AND Outcome = 'Approved'",
                ("@id", run.OthersRequest),
                ("@user", run.UserId)),
            "No approval row by the role.");
    }

    /// <summary>The other person's request is approved before the own-request entries fall back to it.</summary>
    private async Task ApproveIfOpenAsync(MatrixRun run, int changeRequestId)
    {
        if (await Database.ScalarAsync<string>("SELECT Status FROM dbo.ChangeRequests WHERE Id = @id", ("@id", changeRequestId)) == "Submitted")
        {
            await ApproveAsync(await AsAsync(run.User.Key == "approver" ? "backup" : "approver"), changeRequestId);
        }
    }

    private async Task DownloadOwnAsync(MatrixRun run)
    {
        var (name, _) = await DownloadAsync(run.Person, run.OwnRequest!.Value);
        Assert.AreEqual(string.Create(CultureInfo.InvariantCulture, $"CR-{run.OwnRequest}-v1-scripts.zip"), name);
        Assert.AreEqual(
            1,
            await Database.ScalarAsync<int>(
                "SELECT COUNT(*) FROM dbo.AuditEntries WHERE Action = @action AND ChangeRequestId = @id AND ActorUserId = @user",
                ("@action", AuditEntry.ChangeRequestScriptDownloaded),
                ("@id", run.OwnRequest.Value),
                ("@user", run.UserId)),
            "No download row by the role in the audit ledger.");
    }

    private async Task MarkOwnRunAsync(MatrixRun run)
    {
        var own = run.OwnRequest!.Value;
        await MarkRunAsync(run.Person, own);
        // The verification Mark as run starts may already have moved the request on to Verified (DOP-191).
        Assert.AreEqual(
            "Run|1|1",
            await Database.ScalarAsync<string>(
                "SELECT CONCAT(IIF(r.Status = 'Verified', 'Run', r.Status), '|', (SELECT COUNT(*) FROM dbo.ChangeRequestRuns WHERE ChangeRequestId = r.Id AND MarkedByUserId = @user), '|', "
                + "(SELECT COUNT(*) FROM dbo.AuditEntries WHERE Action = @action AND ChangeRequestId = r.Id AND ActorUserId = @user)) FROM dbo.ChangeRequests r WHERE r.Id = @id",
                ("@action", AuditEntry.ChangeRequestMarkedRun),
                ("@id", own),
                ("@user", run.UserId)),
            "Not the status Run or Verified, one run and one marked-run entry by the role.");
    }

    private static int? RequestFor(MatrixRun run, EntryOn on) => on switch
    {
        EntryOn.Page => null,
        EntryOn.OthersRequest => run.OthersRequest,
        _ when run.OwnRequest is { } own => own,
        // A role that can't draft has no request of its own: its own-request entries are checked on the other person's.
        _ when !RoleMatrix.Allows(AppAction.DraftRequest, run.User.Roles) => run.OthersRequest,
        _ => null,
    };

    private static string RequestPath(int changeRequestId) => string.Create(CultureInfo.InvariantCulture, $"/requests/{changeRequestId}");

    private static async Task<string> PageErrorsAsync(Person person)
    {
        var errors = person.Page.GetByTestId(TestIds.NewRequestError).Or(person.Page.GetByTestId(TestIds.RequestError)).Or(person.Page.GetByTestId(TestIds.RequestPreviewFailed));
        var texts = await errors.AllInnerTextsAsync();
        return texts.Count == 0 ? string.Empty : " The page says: " + string.Join(" / ", texts);
    }

    /// <returns>Null when <paramref name="step"/> finished; otherwise the first line of why it didn't.</returns>
    private static async Task<string?> Attempt(Func<Task> step)
    {
        try
        {
            await step();
            return null;
        }
        catch (Exception exception) when (exception is PlaywrightException or PlaywrightAssertionException or TimeoutException or AssertFailedException)
        {
            return exception.Message.Split('\n')[0].Trim();
        }
    }

    private sealed class MatrixRun(LocalOidcUser user, Person person, TestProject project, int othersRequest, int? userId)
    {
        public LocalOidcUser User { get; } = user;

        public string Role => User.Roles.Count == 0 ? Roleless : string.Join(", ", User.Roles);

        public Person Person { get; } = person;

        public TestProject Project { get; } = project;

        public int OthersRequest { get; } = othersRequest;

        public int UserId => userId ?? throw new InvalidOperationException("The person has no platform user: an account with no app role is never registered.");

        public int? OwnRequest { get; set; }

        /// <summary>The actions the pages offered this role that write or open a dialog, finished after the entry points are checked.</summary>
        public List<AppAction> Offered { get; } = [];

        public List<string> Failures { get; } = [];
    }
}
