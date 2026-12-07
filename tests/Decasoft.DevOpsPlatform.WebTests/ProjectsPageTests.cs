using System.Net;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Projects;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Hosts.Web.Components;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Pages;
using Decasoft.DevOpsPlatform.Web.UI.Projects;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Decasoft.DevOpsPlatform.WebTests;

// The Admin page and its service, reached the way the page reaches them: the real callback, Program.cs and the circuit runner.
[TestClass]
public sealed class ProjectsPageTests
{
    private static readonly Guid Member = Guid.Parse("00000000-0000-0000-0000-0000000000d1");
    private static readonly string[] SharingKeys = ["alpha", "bravo", "charlie", "delta", "echo", "foxtrot", "golf"];

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task TheAdminPageListsProjectsEnvironmentsMembersAndUnmappedGroups()
    {
        var scanned = InventoryScan.Start(InMemoryInventory.Subscription, "rg-test", DateTimeOffset.UnixEpoch);
        scanned.Complete(itemsSeen: 1, itemsRemoved: 0, DateTimeOffset.UnixEpoch);
        var inventory = new InMemoryInventory().WithProject("payments", ["rg-test", "rg-not-scanned"], Member).WithScan(scanned);
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = Factory(entra, inventory, settings: Configured("rg-test", "rg-orphan"));
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        await using var page = await RenderedPage.RenderAsync<Projects>(circuit, "/projects");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains($"data-testid=\"{TestIds.ProjectCard}\"", html);
        Assert.Contains("payments", html);
        Assert.Contains("rg-test · subscription 00000000-0000-0000-0000-0000000000a1", html);
        Assert.AreEqual(1, html.Split($"data-testid=\"{TestIds.ProjectNotScanned}\"").Length - 1, "Only rg-not-scanned has no completed scan.");
        Assert.Contains("Not scanned yet", html);
        Assert.Contains(Member.ToString("D"), html);
        Assert.Contains($"data-testid=\"{TestIds.ProjectsUnmappedGroups}\"", html);
        Assert.Contains(">rg-orphan</li>", html);
        Assert.DoesNotContain("<form", html, "Every change opens a dialog; the cards carry no forms.");
        Assert.DoesNotContain("Key: payments", html, "The key only repeats the name.");
    }

    [TestMethod]
    public async Task AGroupTwoProjectsMapIsMarkedOnBothEnvironmentsAndBothCardsWithTheOtherProject()
    {
        var inventory = new InMemoryInventory().WithProject("payments", ["rg-test", "rg-pay"]).WithProject("billing", ["RG-TEST"]).WithProject("audit", ["rg-audit"]);
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = Factory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        await using var page = await RenderedPage.RenderAsync<Projects>(circuit, "/projects");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.AreEqual(2, CountOf(html, $"data-testid=\"{TestIds.ProjectSharedGroup}\""), "Payments' rg-test and billing's RG-TEST; rg-pay and rg-audit are their project's alone.");
        Assert.AreEqual(2, CountOf(html, $"data-testid=\"{TestIds.ProjectHasSharedGroups}\""), "Payments and billing; audit shares nothing.");
        Assert.Contains("title=\"Also used by billing\"", html);
        Assert.Contains("title=\"Also used by payments\"", html);
        Assert.Contains("title=\"Shares resource groups with billing\"", html);
        Assert.Contains("title=\"Shares resource groups with payments\"", html);
    }

    [TestMethod]
    public async Task AProjectWithoutMembersThatSharesAGroupSaysTheOtherProjectsMembersSeeThatGroup()
    {
        var inventory = new InMemoryInventory().WithProject("payments", ["rg-test"]).WithProject("billing", ["RG-TEST"]).WithProject("audit", ["rg-audit"]);
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = Factory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        await using var page = await RenderedPage.RenderAsync<Projects>(circuit, "/projects");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.AreEqual(2, CountOf(html, "No members yet: only approvers and Admins see this project's resources, and members of the projects it shares groups with see those groups."), "Payments and billing.");
        Assert.AreEqual(1, CountOf(html, "No members yet: only approvers and Admins see this project's resources.</p>"), "Audit shares nothing.");
    }

    [TestMethod]
    [DataRow(6, "alpha", "bravo;charlie;delta;echo;foxtrot", false, DisplayName = "Six projects, the environment's first")]
    [DataRow(6, "foxtrot", "alpha;bravo;charlie;delta;echo", false, DisplayName = "Six projects, the environment's last")]
    [DataRow(7, "alpha", "bravo;charlie;delta;echo;foxtrot", true, DisplayName = "Seven projects, the environment's first")]
    [DataRow(7, "golf", "alpha;bravo;charlie;delta;echo", true, DisplayName = "Seven projects, the environment's last")]
    public async Task AnEnvironmentNamesUpToFiveOtherProjectsAndSaysOthersOnlyWhenMoreExist(int projects, string own, string names, bool more)
    {
        var inventory = new InMemoryInventory();
        foreach (var key in SharingKeys.Take(projects).Reverse())
        {
            inventory.WithProject(key, ["rg-test"]);
        }

        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = Factory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        var overview = await circuit.Runner.RunAsync<ProjectAdministration, ProjectsOverviewDto>((s, ct) => s.ListAsync(ct), TestContext.CancellationToken);

        var ownId = overview.Projects.Single(p => p.Name == own).ProjectId;
        var sharing = overview.Environments.Single(e => e.ProjectId == ownId).Sharing;
        Assert.IsNotNull(sharing);
        Assert.AreEqual(names, string.Join(';', sharing.ProjectNames));
        Assert.AreEqual(more, sharing.MoreProjects);
    }

    [TestMethod]
    public async Task AProjectCannotMapItsOwnGroupTwiceButAnotherProjectCan()
    {
        var inventory = new InMemoryInventory().WithProject("payments", ["rg-test"]).WithProject("billing", []);
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = Factory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var payments = inventory.Projects.Projects.Single(p => p.Key == "payments");
        var billing = inventory.Projects.Projects.Single(p => p.Key == "billing");

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => RunAsync(circuit, (s, ct) => s.AddEnvironmentAsync(
            new AddEnvironmentCommand(Guid.NewGuid(), payments.Id, payments.Version, "Again", InMemoryInventory.Subscription, "RG-TEST", EnvironmentKind.Prod, true), ct)));
        await RunAsync(circuit, (s, ct) => s.AddEnvironmentAsync(
            new AddEnvironmentCommand(Guid.NewGuid(), billing.Id, billing.Version, "Shared", InMemoryInventory.Subscription, "RG-TEST", EnvironmentKind.Prod, true), ct));

        Assert.AreEqual(PersistenceErrorCodes.DuplicateKey, refused.Code);
        Assert.AreEqual("payments:rg-test;billing:RG-TEST", string.Join(';', inventory.Projects.Environments.Select(e => $"{inventory.Projects.Projects.Single(p => p.Id == e.ProjectId).Key}:{e.ResourceGroup}")));
    }

    [TestMethod]
    [DataRow(AppRoles.Viewer)]
    [DataRow(AppRoles.Requester)]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.BackupApprover)]
    public async Task OnlyAnAdminReachesThePageOrTheProjects(string role)
    {
        var inventory = new InMemoryInventory().WithProject("payments", ["rg-test"], Member);
        using var entra = new LocalEntra { Roles = [role] };
        await using var factory = Factory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        await using var page = await RenderedPage.RenderAsync<Routes>(circuit, "/projects");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());
        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            circuit.Runner.RunAsync<ProjectAdministration, ProjectsOverviewDto>((s, ct) => s.ListAsync(ct), TestContext.CancellationToken));

        Assert.Contains("You don't have permission to do this.", html);
        Assert.DoesNotContain("payments", html);
        Assert.AreEqual(AuthErrorCodes.Forbidden, refused.Code);
    }

    // The Projects page opens Add environment on a host with no Azure credential; only a list read may fail, not the dialog.
    [TestMethod]
    public async Task TheRealScopeDirectoryIsBuiltWithoutAnAzureCredentialAndOnlyItsReadFails()
    {
        await using var factory = new WebHostFactory(
            "Development",
            settings: new Dictionary<string, string> { ["EntraCheck:ServicePrincipalId"] = string.Empty, ["Azure:Credential"] = "None" });
        using var client = factory.CreateHttpsClient();
        await using var scope = factory.Services.CreateAsyncScope();

        var directory = scope.ServiceProvider.GetRequiredService<IAzureScopeDirectory>();
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => directory.ListAsync(TestContext.CancellationToken));

        Assert.AreEqual("ResourceGraphScopeDirectory", directory.GetType().Name);
        Assert.Contains("Azure:Credential", error.Message);
    }

    [TestMethod]
    public async Task AnAdminsChangesAreAuditedWithWhatChanged()
    {
        var inventory = new InMemoryInventory();
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = Factory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        var projectId = await RunAsync(circuit, (s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        await RunAsync(circuit, (s, ct) => s.RenameProjectAsync(new RenameProjectCommand(Guid.NewGuid(), projectId, 0, "Payments team"), ct));
        var environmentId = await RunAsync(circuit, (s, ct) => s.AddEnvironmentAsync(
            new AddEnvironmentCommand(Guid.NewGuid(), projectId, 1, "Production", InMemoryInventory.Subscription, " rg-test ", EnvironmentKind.Prod, true), ct));
        await RunAsync(circuit, (s, ct) => s.AddMemberAsync(new AddMemberCommand(Guid.NewGuid(), projectId, 2, Member), ct));

        Assert.AreEqual(
            "project.created|Project;project.renamed|Project;project.environment_added|Environment;project.member_added|Member",
            string.Join(';', inventory.Audit.Select(a => $"{a.Action}|{a.Subject}")));
        Assert.IsTrue(inventory.Audit.All(a => a.ActorUserId is > 0), "Each entry names the signed-in Admin.");
        Assert.AreEqual(environmentId, inventory.Audit[2].SubjectId);
        Assert.AreEqual("""{"before":{"key":"payments","name":"Payments"},"after":{"key":"payments","name":"Payments team"}}""", inventory.Audit[1].ChangeJson);
        Assert.AreEqual("rg-test", inventory.Projects.Environments.Single().ResourceGroup, "The group is stored trimmed.");
    }

    [TestMethod]
    public async Task EachEnvironmentShowsItsKindAndAnotherKindMarkedProductionSaysSo()
    {
        var inventory = new InMemoryInventory();
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = Factory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var projectId = await RunAsync(circuit, (s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        await RunAsync(circuit, (s, ct) => s.AddEnvironmentAsync(
            new AddEnvironmentCommand(Guid.NewGuid(), projectId, 0, "Dev", InMemoryInventory.Subscription, "rg-dev", EnvironmentKind.Dev, false), ct));
        await RunAsync(circuit, (s, ct) => s.AddEnvironmentAsync(
            new AddEnvironmentCommand(Guid.NewGuid(), projectId, 1, "Shared test", InMemoryInventory.Subscription, "rg-test", EnvironmentKind.Test, true), ct));
        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => RunAsync(circuit, (s, ct) => s.AddEnvironmentAsync(
            new AddEnvironmentCommand(Guid.NewGuid(), projectId, 2, "Prod", InMemoryInventory.Subscription, "rg-prod", EnvironmentKind.Prod, false), ct)));

        await using var page = await RenderedPage.RenderAsync<Projects>(circuit, "/projects");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.AreEqual(ProjectErrorCodes.EnvironmentKindInvalid, refused.Code);
        Assert.Contains("Development · rg-dev · subscription", html);
        Assert.Contains("Test, treated as production · rg-test · subscription", html);
        Assert.HasCount(2, inventory.Projects.Environments, "The Prod environment that wasn't production was never stored.");
    }

    [TestMethod]
    public async Task AMembersObjectIdNeverEntersTheLedger()
    {
        var inventory = new InMemoryInventory().WithProject("payments", ["rg-test"]);
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = Factory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var project = inventory.Projects.Projects.Single();

        var memberId = await RunAsync(circuit, (s, ct) => s.AddMemberAsync(new AddMemberCommand(Guid.NewGuid(), project.Id, project.Version, Member), ct));
        await RunAsync(circuit, (s, ct) => s.RemoveMemberAsync(new RemoveMemberCommand(Guid.NewGuid(), memberId, 0), ct));

        Assert.AreEqual(
            $$$"""Member|{{{memberId}}}|{"before":null,"after":{"projectId":{{{project.Id}}}}};Member|{{{memberId}}}|{"before":{"projectId":{{{project.Id}}}},"after":null}""",
            string.Join(';', inventory.Audit.Select(a => $"{a.Subject}|{a.SubjectId}|{a.ChangeJson}")));
        Assert.IsFalse(inventory.Audit.Any(a => a.ChangeJson!.Contains(Member.ToString("D"), StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public async Task OnlyTheUnmappedListBeingCutIsSaidWhenOnlyItIs()
    {
        var inventory = new InMemoryInventory().WithProject("payments", ["rg-test"]);
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = Factory(entra, inventory, settings: Configured([.. Enumerable.Range(0, 101).Select(i => $"rg-{i:000}")]));
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        await using var page = await RenderedPage.RenderAsync<Projects>(circuit, "/projects");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains($"data-testid=\"{TestIds.ProjectsUnmappedCapped}\"", html);
        Assert.Contains("Showing the first 100 unmapped resource groups.", html);
        Assert.DoesNotContain($"data-testid=\"{TestIds.ProjectsCapped}\"", html, "No project, environment or member list was cut.");
    }

    [TestMethod]
    public async Task ANameTakenByAnotherProjectInAnyCaseIsRefusedUnderTheName()
    {
        var inventory = new InMemoryInventory().WithProject("payments", ["rg-test"]);
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = Factory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            RunAsync(circuit, (s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "billing", "PAYMENTS"), ct)));

        Assert.AreEqual(ProjectErrorCodes.NameTaken, refused.Code);
        Assert.AreEqual(ProjectField.Name, ProjectsViewModelMapper.FieldOf(refused.Code));
        Assert.ContainsSingle(inventory.Projects.Projects);
        Assert.IsEmpty(inventory.Audit);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    [DataRow(5)]
    [DataRow(6)]
    [DataRow(7)]
    public async Task EveryChangeIsRefusedWhenEntraNoLongerAllowsTheAdmin(int command)
    {
        var inventory = new InMemoryInventory().WithProject("payments", ["rg-test"], Member);
        var directory = new ViewerInEntra();
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = Factory(entra, inventory, directory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var project = inventory.Projects.Projects.Single();
        var environment = inventory.Projects.Environments.Single();
        var member = inventory.Projects.Members.Single();
        var before = Describe(inventory);
        Func<ProjectAdministration, CancellationToken, Task> change = command switch
        {
            0 => (s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "other", "Other"), ct),
            1 => (s, ct) => s.RenameProjectAsync(new RenameProjectCommand(Guid.NewGuid(), project.Id, project.Version, "Renamed"), ct),
            2 => (s, ct) => s.DeleteProjectAsync(new DeleteProjectCommand(Guid.NewGuid(), project.Id, project.Version), ct),
            3 => (s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), project.Id, project.Version, "Test", InMemoryInventory.Subscription, "rg-other", EnvironmentKind.Prod, true), ct),
            4 => (s, ct) => s.ChangeEnvironmentAsync(new ChangeEnvironmentCommand(Guid.NewGuid(), environment.Id, environment.Version, "Renamed", InMemoryInventory.Subscription, "rg-test", EnvironmentKind.Prod, true), ct),
            5 => (s, ct) => s.RemoveEnvironmentAsync(new RemoveEnvironmentCommand(Guid.NewGuid(), environment.Id, environment.Version), ct),
            6 => (s, ct) => s.AddMemberAsync(new AddMemberCommand(Guid.NewGuid(), project.Id, project.Version, Guid.NewGuid()), ct),
            _ => (s, ct) => s.RemoveMemberAsync(new RemoveMemberCommand(Guid.NewGuid(), member.Id, member.Version), ct),
        };

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => circuit.Runner.RunAsync(change, TestContext.CancellationToken));

        Assert.AreEqual(AuthErrorCodes.AccountRevoked, refused.Code);
        Assert.AreEqual(1, directory.Calls);
        Assert.AreEqual(before, Describe(inventory), "Nothing changed.");
        Assert.IsEmpty(inventory.Audit);
    }

    [TestMethod]
    public async Task AChangeReadAtAnOlderVersionIsRefusedAndNotAudited()
    {
        var inventory = new InMemoryInventory().WithProject("payments", ["rg-test"]);
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = Factory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var project = inventory.Projects.Projects.Single();
        var seen = project.Version;
        await RunAsync(circuit, (s, ct) => s.AddMemberAsync(new AddMemberCommand(Guid.NewGuid(), project.Id, seen, Member), ct));

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            RunAsync(circuit, (s, ct) => s.DeleteProjectAsync(new DeleteProjectCommand(Guid.NewGuid(), project.Id, seen), ct)));

        Assert.AreEqual(ProjectErrorCodes.VersionConflict, refused.Code);
        Assert.ContainsSingle(inventory.Projects.Projects);
        Assert.AreEqual(AuditEntry.MemberAdded, Assert.ContainsSingle(inventory.Audit).Action);
    }

    [TestMethod]
    public async Task AProjectWithEnvironmentsOrMembersIsNotDeleted()
    {
        var inventory = new InMemoryInventory().WithProject("payments", ["rg-test"]);
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = Factory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var project = inventory.Projects.Projects.Single();

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            RunAsync(circuit, (s, ct) => s.DeleteProjectAsync(new DeleteProjectCommand(Guid.NewGuid(), project.Id, project.Version), ct)));

        Assert.AreEqual(ProjectErrorCodes.ProjectNotEmpty, refused.Code);
        Assert.ContainsSingle(inventory.Projects.Projects);
        Assert.IsEmpty(inventory.Audit);
    }

    [TestMethod]
    public async Task ARepeatedCommandChangesNothingTwice()
    {
        var inventory = new InMemoryInventory().WithProject("payments", ["rg-test"]);
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = Factory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var project = inventory.Projects.Projects.Single();
        var rename = new RenameProjectCommand(Guid.NewGuid(), project.Id, project.Version, "Payments team");

        await RunAsync(circuit, (s, ct) => s.RenameProjectAsync(rename, ct));
        await RunAsync(circuit, (s, ct) => s.RenameProjectAsync(rename, ct));

        Assert.AreEqual(project.Version, rename.ExpectedVersion + 1, "Renamed once.");
        Assert.ContainsSingle(inventory.Audit);
    }

    [TestMethod]
    [DataRow("rename another project")]
    [DataRow("delete the project")]
    [DataRow("create a project")]
    [DataRow("add an environment")]
    [DataRow("change an environment")]
    [DataRow("remove an environment")]
    [DataRow("add a member")]
    [DataRow("remove a member")]
    public async Task ARenamesKeyReusedForAnotherChangeIsRefusedAndChangesNothing(string reuse)
    {
        var inventory = new InMemoryInventory().WithProject("payments", ["rg-test"], Member).WithProject("billing", []);
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = Factory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var payments = inventory.Projects.Projects.Single(p => p.Key == "payments");
        var billing = inventory.Projects.Projects.Single(p => p.Key == "billing");
        var environment = inventory.Projects.Environments.Single();
        var member = inventory.Projects.Members.Single();
        var key = Guid.NewGuid();
        await RunAsync(circuit, (s, ct) => s.RenameProjectAsync(new RenameProjectCommand(key, payments.Id, payments.Version, "Payments team"), ct));
        var before = Describe(inventory);

        Func<ProjectAdministration, CancellationToken, Task> change = reuse switch
        {
            "rename another project" => (s, ct) => s.RenameProjectAsync(new RenameProjectCommand(key, billing.Id, billing.Version, "Billing team"), ct),
            "delete the project" => (s, ct) => s.DeleteProjectAsync(new DeleteProjectCommand(key, payments.Id, payments.Version), ct),
            "create a project" => (s, ct) => s.CreateProjectAsync(new CreateProjectCommand(key, "audit", "Audit"), ct),
            "add an environment" => (s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(key, billing.Id, billing.Version, "Dev", InMemoryInventory.Subscription, "rg-billing", EnvironmentKind.Dev, false), ct),
            "change an environment" => (s, ct) => s.ChangeEnvironmentAsync(new ChangeEnvironmentCommand(key, environment.Id, environment.Version, "Renamed", environment.SubscriptionId, environment.ResourceGroup, environment.Kind, environment.IsProduction), ct),
            "remove an environment" => (s, ct) => s.RemoveEnvironmentAsync(new RemoveEnvironmentCommand(key, environment.Id, environment.Version), ct),
            "add a member" => (s, ct) => s.AddMemberAsync(new AddMemberCommand(key, billing.Id, billing.Version, Member), ct),
            "remove a member" => (s, ct) => s.RemoveMemberAsync(new RemoveMemberCommand(key, member.Id, member.Version), ct),
            _ => throw new ArgumentOutOfRangeException(nameof(reuse), reuse, "Unknown change."),
        };
        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => circuit.Runner.RunAsync(change, TestContext.CancellationToken));

        Assert.AreEqual(ProjectErrorCodes.CreationKeyInUse, refused.Code);
        Assert.AreEqual(before, Describe(inventory), "Nothing changed.");
        Assert.AreEqual(AuditEntry.ProjectRenamed, Assert.ContainsSingle(inventory.Audit).Action);
    }

    [TestMethod]
    [DataRow("a project with another key")]
    [DataRow("an environment of another project")]
    [DataRow("another person as member")]
    public async Task AnAddsKeyReusedForAnotherAddIsRefusedAndChangesNothing(string reuse)
    {
        var inventory = new InMemoryInventory().WithProject("payments", []).WithProject("billing", []);
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = Factory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var payments = inventory.Projects.Projects.Single(p => p.Key == "payments");
        var billing = inventory.Projects.Projects.Single(p => p.Key == "billing");
        var key = Guid.NewGuid();
        var other = Guid.Parse("00000000-0000-0000-0000-0000000000d2");
        (Func<ProjectAdministration, CancellationToken, Task<int>> First, Func<ProjectAdministration, CancellationToken, Task<int>> Again) adds = reuse switch
        {
            "a project with another key" => (
                (s, ct) => s.CreateProjectAsync(new CreateProjectCommand(key, "audit", "Audit"), ct),
                (s, ct) => s.CreateProjectAsync(new CreateProjectCommand(key, "audit-two", "Audit two"), ct)),
            "an environment of another project" => (
                (s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(key, payments.Id, payments.Version, "Dev", InMemoryInventory.Subscription, "rg-pay", EnvironmentKind.Dev, false), ct),
                (s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(key, billing.Id, billing.Version, "Dev", InMemoryInventory.Subscription, "rg-pay", EnvironmentKind.Dev, false), ct)),
            "another person as member" => (
                (s, ct) => s.AddMemberAsync(new AddMemberCommand(key, payments.Id, payments.Version, Member), ct),
                (s, ct) => s.AddMemberAsync(new AddMemberCommand(key, payments.Id, payments.Version, other), ct)),
            _ => throw new ArgumentOutOfRangeException(nameof(reuse), reuse, "Unknown change."),
        };
        await RunAsync(circuit, adds.First);
        var before = Describe(inventory);

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => RunAsync(circuit, adds.Again));

        Assert.AreEqual(ProjectErrorCodes.CreationKeyInUse, refused.Code);
        Assert.AreEqual(before, Describe(inventory), "Nothing changed.");
        Assert.ContainsSingle(inventory.Audit);
    }

    private static string Describe(InMemoryInventory inventory) =>
        string.Join(';',
            inventory.Projects.Projects.Select(p => $"P{p.Id}:{p.Key}:{p.Name}:{p.Version}")
                .Concat(inventory.Projects.Environments.Select(e => $"E{e.Id}:{e.Name}:{e.ResourceGroup}:{e.Version}"))
                .Concat(inventory.Projects.Members.Select(m => $"M{m.Id}:{m.MemberObjectId}:{m.Version}")));

    private static int CountOf(string html, string text) => html.Split(text).Length - 1;

    private Task RunAsync(TestCircuit circuit, Func<ProjectAdministration, CancellationToken, Task> change) =>
        circuit.Runner.RunAsync(change, TestContext.CancellationToken);

    private Task<int> RunAsync(TestCircuit circuit, Func<ProjectAdministration, CancellationToken, Task<int>> change) =>
        circuit.Runner.RunAsync(change, TestContext.CancellationToken);

    private static Dictionary<string, string> Configured(params string[] resourceGroups)
    {
        var settings = new Dictionary<string, string>();
        for (var i = 0; i < resourceGroups.Length; i++)
        {
            settings[$"Inventory:ResourceGroups:{i}:SubscriptionId"] = InMemoryInventory.Subscription.ToString("D");
            settings[$"Inventory:ResourceGroups:{i}:ResourceGroup"] = resourceGroups[i];
        }

        return settings;
    }

    private static WebHostFactory Factory(LocalEntra entra, InMemoryInventory inventory, IEntraDirectory? directory = null, IReadOnlyDictionary<string, string>? settings = null) =>
        new(localEntra: entra, settings: settings, configureServices: services =>
        {
            inventory.ReplaceRepositories(services);
            InMemoryInventory.ReplaceUnitOfWork(services);
            if (directory is not null)
            {
                services.RemoveAll<IEntraDirectory>();
                services.AddSingleton(directory);
            }
        });

    /// <summary>The account exists and is enabled, but Entra ID assigns it only the Viewer role now.</summary>
    private sealed class ViewerInEntra : IEntraDirectory
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Task<EntraAccount?> FindAccountAsync(Guid objectId, EntraApplication application, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult<EntraAccount?>(new EntraAccount(AccountEnabled: true, [AppRoles.Viewer]));
        }
    }
}
