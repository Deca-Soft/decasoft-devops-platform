using System.Linq.Expressions;
using System.Text.Json.Nodes;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.UnitTests.Requests;
using Decasoft.DevOpsPlatform.UnitTests.Secrets;

namespace Decasoft.DevOpsPlatform.UnitTests.Conversations;

[TestClass]
public sealed class InventoryToolTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Subscription = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid Member = Guid.Parse("7c1d2e3f-0000-4000-8000-000000000007");

    internal static Guid SubscriptionId => Subscription;

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task AProjectKeyOutsideTheCallersVisibilityAnswersAsOneThatDoesNotExist()
    {
        var reads = Estate();

        var hidden = await CheckAsync(new InventoryListResourcesTool(reads, Scope(AppRoles.Requester)), new ListResourcesInput("payroll", "prod", null, null, null));
        var missing = await CheckAsync(new InventoryListResourcesTool(reads, Scope(AppRoles.Requester)), new ListResourcesInput("nothing", "prod", null, null, null));

        Assert.AreEqual(missing!.ResultCode, hidden!.ResultCode);
        Assert.AreEqual($"{AgentErrors.NotVisibleOutcome}|{AgentErrors.NotFoundOutcome}", $"{hidden.LedgerOutcome}|{missing.LedgerOutcome}");
    }

    [TestMethod]
    public async Task AnEnvironmentOutsideTheCallersVisibilityAnswersAsOneThatDoesNotExist()
    {
        var reads = Estate();
        reads.Environments.Add(new("billing", "prod", Subscription, "rg-billing-prod", []));

        var hidden = await CheckAsync(new InventoryListResourcesTool(reads, Scope(AppRoles.Requester)), new ListResourcesInput("billing", "prod", null, null, null));
        var missing = await CheckAsync(new InventoryListResourcesTool(reads, Scope(AppRoles.Requester)), new ListResourcesInput("billing", "staging", null, null, null));

        Assert.AreEqual(missing!.ResultCode, hidden!.ResultCode);
        Assert.AreEqual($"{AgentErrors.NotVisibleOutcome}|{AgentErrors.NotFoundOutcome}", $"{hidden.LedgerOutcome}|{missing.LedgerOutcome}");
    }

    [TestMethod]
    public async Task AResourceRefOutsideTheCallersVisibilityAnswersAsOneThatDoesNotExist()
    {
        var reads = Estate();
        var payrollItem = reads.Items.Single(i => i.Name == "stpayroll01").Id;

        var hidden = await CheckAsync(new InventoryGetResourceTool(reads, Scope(AppRoles.Requester)), new GetResourceInput(payrollItem));
        var missing = await CheckAsync(new InventoryGetResourceTool(reads, Scope(AppRoles.Requester)), new GetResourceInput(9999));

        Assert.AreEqual(missing!.ResultCode, hidden!.ResultCode);
        Assert.AreEqual($"{AgentErrors.NotVisibleOutcome}|{AgentErrors.NotFoundOutcome}", $"{hidden.LedgerOutcome}|{missing.LedgerOutcome}");
    }

    [TestMethod]
    public async Task ResolveNamesAnswersNoneVisibleForANameOnlyOutsideVisibilityAndForOneThatDoesNotExist()
    {
        var result = await ResolveAsync(Estate(), AppRoles.Requester, new ResolveNamesInput(["stpayroll01", "stnothing99"], null, null));

        Assert.AreEqual("stpayroll01:none_visible:0,stnothing99:none_visible:0", Describe(result));
    }

    [TestMethod]
    public async Task ANameInASharedGroupVisibleThroughTwoProjectsComesBackAsSeveralWithBothRefs()
    {
        var reads = Estate();
        reads.Environments.Add(new("analytics", "dev", Subscription, "rg-billing-dev", [Member]));

        var result = await ResolveAsync(reads, AppRoles.Requester, new ResolveNamesInput(["stbilling01"], null, null));

        var resolved = Assert.ContainsSingle(result.Names);
        Assert.AreEqual(InventoryResolveNamesTool.Several, resolved.Match);
        Assert.AreEqual("analytics/dev,billing/dev", string.Join(',', resolved.Candidates.Select(c => $"{c.ProjectKey}/{c.Environment}").Order(StringComparer.Ordinal)));
        Assert.HasCount(1, resolved.Candidates.Select(c => c.ResourceRef).Distinct(), "Both candidates are the same resource.");
    }

    [TestMethod]
    public async Task ARequesterNeverSeesAResourceOfAProjectTheyAreNotAMemberOfThroughAnyTool()
    {
        var reads = Estate();
        var payrollItem = reads.Items.Single(i => i.Name == "stpayroll01").Id;

        var listed = await CheckAsync(new InventoryListResourcesTool(reads, Scope(AppRoles.Requester)), new ListResourcesInput("payroll", "prod", null, null, null));
        var got = await CheckAsync(new InventoryGetResourceTool(reads, Scope(AppRoles.Requester)), new GetResourceInput(payrollItem));
        var resolved = await ResolveAsync(reads, AppRoles.Requester, new ResolveNamesInput(["stpayroll01"], null, null));

        Assert.IsNotNull(listed);
        Assert.IsNotNull(got);
        Assert.AreEqual(InventoryResolveNamesTool.NoneVisible, Assert.ContainsSingle(resolved.Names).Match);
    }

    [TestMethod]
    public async Task AnAdminSeesAResourceInAnUnmappedGroupMarkedNotInAnyProjectAndAnApproverDoesNot()
    {
        var reads = Estate();
        var orphan = reads.Items.Single(i => i.Name == "storphan01").Id;
        var adminTool = new InventoryGetResourceTool(reads, Scope(AppRoles.Admin));

        var admin = await CheckAsync(adminTool, new GetResourceInput(orphan));
        var got = (GetResourceResult)await adminTool.RunAsync(new GetResourceInput(orphan), TestContext.CancellationToken);
        var approver = await CheckAsync(new InventoryGetResourceTool(reads, Scope(AppRoles.Approver)), new GetResourceInput(orphan));
        var resolved = await ResolveAsync(reads, AppRoles.Admin, new ResolveNamesInput(["storphan01"], null, null));

        Assert.IsNull(admin);
        Assert.IsTrue(got.NotInAnyProject);
        Assert.IsEmpty(got.Placements);
        Assert.IsTrue(Assert.ContainsSingle(Assert.ContainsSingle(resolved.Names).Candidates).NotInAnyProject);
        Assert.AreEqual($"{AgentErrors.ToolNotFound}|{AgentErrors.NotVisibleOutcome}", $"{approver!.ResultCode}|{approver.LedgerOutcome}");
    }

    [TestMethod]
    public async Task APageTokenEditedToAnotherStartingPointStillReturnsOnlyVisibleRows()
    {
        var reads = Estate();
        reads.AddItem("stbilling02", "rg-billing-dev");
        var tool = new InventoryListResourcesTool(reads, Scope(AppRoles.Requester));
        var input = new ListResourcesInput("billing", "dev", null, null, PageToken: "1");

        Assert.IsNull(await CheckAsync(tool, input));
        var page = (ListResourcesResult)await tool.RunAsync(input, TestContext.CancellationToken);

        Assert.IsNotEmpty(page.Rows);
        Assert.AreEqual("stbilling02", string.Join(',', page.Rows.Select(r => r.Name)), "Rows 2 and 3, of other groups, come after the edited start and stay out.");
    }

    [TestMethod]
    public async Task FiftyOneMatchingResourcesReturnFiftyRowsAndSayTheListWasCut()
    {
        var reads = Estate();
        for (var i = 0; i < 50; i++)
        {
            reads.AddItem($"stbulk{i:00}", "rg-billing-dev");
        }

        var tool = new InventoryListResourcesTool(reads, Scope(AppRoles.Requester));
        var input = new ListResourcesInput("billing", "dev", null, null, null);
        Assert.IsNull(await CheckAsync(tool, input));

        var page = (ListResourcesResult)await tool.RunAsync(input, TestContext.CancellationToken);

        Assert.AreEqual($"50|True|{page.Rows[^1].ResourceRef}", $"{page.Rows.Count}|{page.Truncated}|{page.NextPageToken}");
    }

    [TestMethod]
    public async Task PagingThroughSixtyResourcesWithTenTagsEachReturnsAllSixtyWhenTheByteLimitCutsAPage()
    {
        var reads = Estate();
        var tags = System.Text.Json.JsonSerializer.Serialize(Enumerable.Range(1, 10).ToDictionary(t => $"tag{t:00}", t => new string('v', 40)));
        for (var i = 0; i < 60; i++)
        {
            reads.AddItem($"stbulk{i:00}", "rg-billing-dev", tags);
        }

        var expected = reads.Items.Where(i => i.ResourceGroup == "rg-billing-dev").Select(i => i.Id).ToList();
        var curator = Curator(new AgentLimits());
        var pages = new List<List<int>>();
        string? token = null;
        do
        {
            var tool = new InventoryListResourcesTool(reads, Scope(AppRoles.Requester));
            var input = new ListResourcesInput("billing", "dev", null, null, token);
            Assert.IsNull(await CheckAsync(tool, input));
            var page = JsonNode.Parse(curator.Curate(await tool.RunAsync(input, TestContext.CancellationToken)))!.AsObject();
            pages.Add([.. page["rows"]!.AsArray().Select(r => r!["resourceRef"]!.GetValue<int>())]);
            token = page["nextPageToken"]?.GetValue<string>();
        }
        while (token is not null && pages.Count < 10);

        CollectionAssert.AreEqual(expected, pages.SelectMany(p => p).ToList());
        Assert.IsLessThan(InventoryListResourcesTool.PageSize, pages[0].Count, "The byte limit cut the first page.");
    }

    [TestMethod]
    public async Task ResolveNamesMatchesTheProjectKeyAndEnvironmentIgnoringCaseAsSqlDoes()
    {
        var result = await ResolveAsync(Estate(), AppRoles.Requester, new ResolveNamesInput(["stbilling01"], "Billing", "Dev"));

        Assert.AreEqual("stbilling01:exact:1", Describe(result));
    }

    [TestMethod]
    public async Task ANameTheSharedReadCapCutOffIsNamedAsNotCheckedNeverAsNoneVisible()
    {
        var reads = Estate();
        for (var i = 0; i < 61; i++)
        {
            reads.AddItem("stmany", "rg-billing-dev");
        }

        reads.AddItem("zzlast", "rg-billing-dev");
        var tool = new InventoryResolveNamesTool(reads, Scope(AppRoles.Requester));
        var input = new ResolveNamesInput(["stmany", "zzlast"], null, null);
        Assert.IsNull(await CheckAsync(tool, input));

        var json = JsonNode.Parse(Curator(new AgentLimits()).Curate(await tool.RunAsync(input, TestContext.CancellationToken)))!.AsObject();

        Assert.AreEqual("stmany:several", string.Join(',', json["names"]!.AsArray().Select(n => $"{n!["name"]}:{n["match"]}")));
        Assert.AreEqual("zzlast", string.Join(',', json["notChecked"]?.AsArray().Select(n => n!.GetValue<string>()) ?? []));
        Assert.IsTrue(json["truncated"]?.GetValue<bool>());
    }

    [TestMethod]
    public async Task ResolveNamesCutToTheByteLimitNamesEveryNameItLeftOut()
    {
        var reads = Estate();
        var names = Enumerable.Range(0, 10).Select(i => $"stname{i}").ToList();
        foreach (var name in names)
        {
            reads.AddItem(name, "rg-billing-dev");
        }

        var tool = new InventoryResolveNamesTool(reads, Scope(AppRoles.Requester));
        var input = new ResolveNamesInput(names, null, null);
        Assert.IsNull(await CheckAsync(tool, input));

        var json = JsonNode.Parse(Curator(new AgentLimits { MaxToolResultBytes = 700 }).Curate(await tool.RunAsync(input, TestContext.CancellationToken)))!.AsObject();

        var answered = json["names"]!.AsArray().Select(n => n!["name"]!.GetValue<string>()).ToList();
        var left = json["notChecked"]?.AsArray().Select(n => n!.GetValue<string>()).ToList() ?? [];
        Assert.IsNotEmpty(left);
        CollectionAssert.AreEqual(names, answered.Concat(left).ToList());
        Assert.IsTrue(json["truncated"]?.GetValue<bool>());
    }

    [TestMethod]
    public void TagsAreUntrustedAtMostFifteenEachKeyCutAt64AndValueAt128()
    {
        var tags = Enumerable.Range(1, 17).ToDictionary(i => i == 1 ? new string('k', 70) : $"tag{i:00}", i => i == 1 ? new string('v', 130) : "x");

        var untrusted = InventoryToolRows.Untrusted(System.Text.Json.JsonSerializer.Serialize(tags));

        Assert.AreEqual($"{ToolText.MaxTags}|2", $"{untrusted.Tags.Count}|{untrusted.TagsCut}");
        var (key, value) = untrusted.Tags.Single(t => t.Key.StartsWith("kkk", StringComparison.Ordinal));
        Assert.AreEqual($"{new string('k', 64)}…[truncated 6]|{new string('v', 128)}…[truncated 2]", $"{key}|{value}");
    }

    private async Task<ToolDenial?> CheckAsync(IAgentTool tool, object input) => await tool.CheckAsync(input, TestContext.CancellationToken);

    private async Task<ResolveNamesResult> ResolveAsync(FakeInventoryReads reads, string role, ResolveNamesInput input)
    {
        var tool = new InventoryResolveNamesTool(reads, Scope(role));
        Assert.IsNull(await tool.CheckAsync(input, TestContext.CancellationToken));
        return (ResolveNamesResult)await tool.RunAsync(input, TestContext.CancellationToken);
    }

    private static ToolResultCurator Curator(AgentLimits limits) => new(ScanAnswers.Scanner(ScanAnswers.Finishing), limits);

    private static string Describe(ResolveNamesResult result) => string.Join(',', result.Names.Select(n => $"{n.Name}:{n.Match}:{n.Candidates.Count}"));

    private static VisibleScopeResolver Scope(string role) => new(new RequestUserWithObjectId(Member, role));

    private static FakeInventoryReads Estate()
    {
        var reads = new FakeInventoryReads();
        reads.Environments.Add(new("billing", "dev", Subscription, "rg-billing-dev", [Member]));
        reads.Environments.Add(new("payroll", "prod", Subscription, "rg-payroll-prod", []));
        reads.AddItem("stbilling01", "rg-billing-dev", """{"owner":"billing"}""");
        reads.AddItem("stpayroll01", "rg-payroll-prod");
        reads.AddItem("storphan01", "rg-orphans");
        return reads;
    }

    private sealed class RequestUserWithObjectId(Guid objectId, string role) : Decasoft.DevOpsPlatform.Domain.Abstractions.ICurrentUser
    {
        public int UserId => 7;

        public Guid ObjectId => objectId;

        public IReadOnlyList<string> Roles => [role];

        public DateTimeOffset? SessionIssuedAtUtc => At;
    }

    internal sealed record FakeEnvironment(string ProjectKey, string Name, Guid SubscriptionId, string ResourceGroup, HashSet<Guid> Members)
    {
        public Decasoft.DevOpsPlatform.Domain.Projects.EnvironmentKind Kind { get; init; } = Decasoft.DevOpsPlatform.Domain.Projects.EnvironmentKind.Dev;
    }

    // The SQL reads' rules in memory: a group is visible through an environment that maps it (and, for a member scope, whose
    // project the person belongs to), every group for All.
    internal sealed class FakeInventoryReads : IInventoryToolReads
    {
        public List<FakeEnvironment> Environments { get; } = [];

        public List<InventoryItem> Items { get; } = [];

        public void AddItem(string name, string resourceGroup, string tagsJson = "{}", string type = "Microsoft.Storage/storageAccounts", string location = "brazilsouth")
        {
            var item = InventoryItem.Create($"/subscriptions/{Subscription}/resourceGroups/{resourceGroup}/providers/{type}/{name}", Subscription, resourceGroup, name, type, location, tagsJson, scanId: 1, At);
            typeof(InventoryItem).GetProperty(nameof(InventoryItem.Id))!.SetValue(item, Items.Count + 1);
            Items.Add(item);
        }

        public Task<ScopedEnvironment?> FindEnvironmentAsync(string projectKey, string environment, InventoryScope scope, CancellationToken cancellationToken) =>
            Task.FromResult(Environments.Where(e => string.Equals(e.ProjectKey, projectKey, StringComparison.OrdinalIgnoreCase) && string.Equals(e.Name, environment, StringComparison.OrdinalIgnoreCase))
                .Select(e => new ScopedEnvironment(e.ProjectKey, e.Name, e.Kind, e.SubscriptionId, ResourceGroupNames.KeyOf(e.ResourceGroup), Sees(scope, e), Environments.IndexOf(e) + 1, Environments.Select(x => x.ProjectKey).Distinct().ToList().IndexOf(e.ProjectKey) + 1, e.Kind == Decasoft.DevOpsPlatform.Domain.Projects.EnvironmentKind.Prod))
                .FirstOrDefault());

        public Task<IReadOnlyList<TResult>> ListInGroupAsync<TResult>(
            Guid subscriptionId, string resourceGroupKey, string? type, string? nameContains, int afterId, int maxCount, Expression<Func<InventoryItem, TResult>> selector, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TResult>>([.. Items.Where(i => i.SubscriptionId == subscriptionId && i.ResourceGroupKey == resourceGroupKey && i.Id > afterId
                && (type is null || i.Type == type) && (nameContains is null || i.Name.Contains(nameContains, StringComparison.OrdinalIgnoreCase))).OrderBy(i => i.Id).Take(maxCount).Select(selector.Compile())]);

        public Task<(bool Exists, TResult? Row)> GetAsync<TResult>(int itemId, InventoryScope scope, Expression<Func<InventoryItem, TResult>> selector, CancellationToken cancellationToken)
        {
            var item = Items.SingleOrDefault(i => i.Id == itemId);
            return Task.FromResult<(bool, TResult?)>((item is not null, item is not null && Sees(scope, item) ? selector.Compile()(item) : default));
        }

        public Task<IReadOnlyList<TResult>> ListNamedAsync<TResult>(
            IReadOnlyCollection<string> names, InventoryScope scope, int maxCount, Expression<Func<InventoryItem, TResult>> selector, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TResult>>([.. Items.Where(i => names.Contains(i.Name, StringComparer.OrdinalIgnoreCase) && Sees(scope, i)).OrderBy(i => i.Name).ThenBy(i => i.Id).Take(maxCount).Select(selector.Compile())]);

        public Task<IReadOnlyList<GroupPlacement>> ListPlacementsAsync(IReadOnlyCollection<InventoryGroupKey> groups, InventoryScope scope, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<GroupPlacement>>([.. Environments
                .Where(e => groups.Any(g => g.SubscriptionId == e.SubscriptionId && ResourceGroupNames.KeyOf(g.ResourceGroup) == ResourceGroupNames.KeyOf(e.ResourceGroup)) && Sees(scope, e))
                .OrderBy(e => e.ProjectKey, StringComparer.Ordinal).ThenBy(e => e.Name, StringComparer.Ordinal)
                .Select(e => new GroupPlacement(e.SubscriptionId, ResourceGroupNames.KeyOf(e.ResourceGroup), e.ProjectKey, e.Name))]);

        private static bool Sees(InventoryScope scope, FakeEnvironment environment) =>
            scope.Kind is InventoryScopeKind.All or InventoryScopeKind.Mapped || (scope.Kind == InventoryScopeKind.Member && environment.Members.Contains(scope.MemberObjectId!.Value));

        private bool Sees(InventoryScope scope, InventoryItem item) =>
            scope.Kind == InventoryScopeKind.All
            || Environments.Any(e => e.SubscriptionId == item.SubscriptionId && ResourceGroupNames.KeyOf(e.ResourceGroup) == item.ResourceGroupKey && Sees(scope, e));
    }
}
