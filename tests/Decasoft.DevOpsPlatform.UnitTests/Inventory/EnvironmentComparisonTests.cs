using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.UnitTests.Conversations;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

[TestClass]
public sealed class EnvironmentComparisonTests
{
    private const string Sites = "Microsoft.Web/sites";
    private const string Storage = "Microsoft.Storage/storageAccounts";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow("dev-billing", "prod-billing", DisplayName = "token at the start")]
    [DataRow("billing-dev", "billing-prod", DisplayName = "token at the end")]
    [DataRow("billing-dev-api", "billing-prod-api", DisplayName = "token in the middle")]
    [DataRow("billing_dev_api", "billing_prod_api", DisplayName = "token in the middle, underscores")]
    [DataRow("vnet_core-dev", "vnet_core", DisplayName = "the separators left keep their characters")]
    [DataRow("billing-Dev", "billing-PROD", DisplayName = "token in another case")]
    [DataRow("billing-dev", "billing-production", DisplayName = "the kind's name as the token")]
    public void ResourcesWhoseNamesDifferOnlyByTheEnvironmentTokenPairByName(string sourceName, string targetName)
    {
        var result = EnvironmentComparison.Compare(Env("dev", "Dev", R(1, sourceName, Sites)), Env("production", "Prod", R(2, targetName, Sites)));

        var pair = Assert.ContainsSingle(result.Pairs);
        Assert.AreEqual($"1|2|{EnvironmentComparison.NameRule}|", $"{pair.Source.Ref}|{pair.Target.Ref}|{pair.Rule}|{string.Join(',', pair.Differences)}");
        Assert.IsEmpty(result.NotCompared);
    }

    [TestMethod]
    public void ATokenThatIsOnlyPartOfAWordIsNotRemoved()
    {
        var result = EnvironmentComparison.Compare(Env("dev", "Dev", R(1, "devices-api", Sites)), Env("prod", "Prod", R(2, "ices-api", Sites)));

        Assert.IsEmpty(result.Pairs);
        Assert.HasCount(2, result.NotCompared);
    }

    [TestMethod]
    public void NamesWhoseSeparatorsDifferOnceTheTokenIsRemovedDoNotPair()
    {
        var result = EnvironmentComparison.Compare(Env("dev", "Dev", R(1, "a_b-dev", Sites)), Env("prod", "Prod", R(2, "a-b_prod", Sites)));

        Assert.IsEmpty(result.Pairs);
        Assert.AreEqual("1:no_pair,2:no_pair", Describe(result));
    }

    [TestMethod]
    public void ALogicalNameTagOnBothWinsOverTheName()
    {
        var result = EnvironmentComparison.Compare(
            Env("dev", "Dev", R(1, "billing-dev", Sites, tag: "billing-web"), R(3, "api-dev", Sites, tag: "first")),
            Env("prod", "Prod", R(2, "stuff-prod", Sites, tag: "billing-web"), R(4, "api-prod", Sites, tag: "second")));

        var pair = Assert.ContainsSingle(result.Pairs);
        Assert.AreEqual($"1|2|{EnvironmentComparison.TagRule}|billing-web", $"{pair.Source.Ref}|{pair.Target.Ref}|{pair.Rule}|{pair.LogicalName}");
        Assert.AreEqual("3:no_pair,4:no_pair", Describe(result), "Tagged differently on both sides, the same name doesn't pair them.");
    }

    [TestMethod]
    public void AResourceWithNoPartnerIsNotComparedAsNoPairNeverAsOnlyInOneEnvironment()
    {
        var result = EnvironmentComparison.Compare(Env("dev", "Dev", R(1, "billing-dev", Sites)), Env("prod", "Prod", R(2, "payroll-prod", Sites)));

        Assert.IsEmpty(result.Pairs);
        Assert.AreEqual("1:no_pair,2:no_pair", Describe(result));
        Assert.AreEqual("source,target", string.Join(',', result.NotCompared.Select(n => n.Side)));
    }

    [TestMethod]
    public void TwoCandidatesForOnePairAreAmbiguousAndNeitherIsChosen()
    {
        var result = EnvironmentComparison.Compare(
            Env("dev", "Dev", R(1, "billing-dev", Sites)),
            Env("prod", "Prod", R(2, "billing-prod", Sites), R(3, "prod-billing", Sites)));

        Assert.IsEmpty(result.Pairs);
        Assert.AreEqual("1:ambiguous,2:ambiguous,3:ambiguous", Describe(result));
    }

    [TestMethod]
    public void APairWithADifferentTypeOrLocationIsListedAsDifferent()
    {
        var result = EnvironmentComparison.Compare(
            Env("dev", "Dev", R(1, "billing-dev", Sites, location: "brazilsouth"), R(3, "cache-dev", Storage, tag: "cache")),
            Env("prod", "Prod", R(2, "billing-prod", Sites, location: "eastus"), R(4, "cache-prod", Sites, tag: "cache")));

        Assert.AreEqual("1-2:location,3-4:type", string.Join(',', result.Pairs.OrderBy(p => p.Source.Ref).Select(p => $"{p.Source.Ref}-{p.Target.Ref}:{string.Join('+', p.Differences)}")));
    }

    [TestMethod]
    public void ResourcesOfDifferentTypesNeverPairByName()
    {
        var result = EnvironmentComparison.Compare(Env("dev", "Dev", R(1, "billing-dev", Sites)), Env("prod", "Prod", R(2, "billing-prod", Storage)));

        Assert.IsEmpty(result.Pairs);
        Assert.AreEqual("1:no_pair,2:no_pair", Describe(result));
    }

    [TestMethod]
    public async Task AnEnvironmentOutsideTheCallersVisibilityAnswersAsOneThatDoesNotExist()
    {
        var reads = new InventoryToolTests.FakeInventoryReads();
        var member = Requests.RequestUser.ObjectIdOf(7);
        reads.Environments.Add(new("billing", "dev", Guid.Empty, "rg-billing-dev", [member]));
        reads.Environments.Add(new("billing", "prod", Guid.Empty, "rg-billing-prod", []));
        var scope = new VisibleScopeResolver(new Requests.RequestUser(7, AppRoles.Requester));

        var hidden = await new InventoryCompareEnvironmentsTool(reads, scope).CheckAsync(new CompareEnvironmentsInput("billing", "dev", "prod"), TestContext.CancellationToken);
        var missing = await new InventoryCompareEnvironmentsTool(reads, scope).CheckAsync(new CompareEnvironmentsInput("billing", "dev", "staging"), TestContext.CancellationToken);

        Assert.AreEqual($"{AgentErrors.ToolNotFound}|{AgentErrors.ToolNotFound}", $"{hidden!.ResultCode}|{missing!.ResultCode}");
        Assert.AreEqual($"{AgentErrors.NotVisibleOutcome}|{AgentErrors.NotFoundOutcome}", $"{hidden.LedgerOutcome}|{missing.LedgerOutcome}");
    }

    [TestMethod]
    public async Task TheResultIsCappedAndSaysSoWhenCut()
    {
        var reads = new InventoryToolTests.FakeInventoryReads();
        reads.Environments.Add(new("billing", "dev", InventoryToolTests.SubscriptionId, "rg-billing-dev", []));
        reads.Environments.Add(new("billing", "prod", InventoryToolTests.SubscriptionId, "rg-billing-prod", []));
        for (var i = 0; i < 120; i++)
        {
            reads.AddItem($"lonely{i:000}-dev", "rg-billing-dev", type: Sites);
        }

        reads.AddItem("billing-dev", "rg-billing-dev", type: Sites);
        reads.AddItem("billing-prod", "rg-billing-prod", type: Sites);
        var tool = new InventoryCompareEnvironmentsTool(reads, new VisibleScopeResolver(new Requests.RequestUser(7, AppRoles.Approver)));
        var input = new CompareEnvironmentsInput("billing", "dev", "prod");
        Assert.IsNull(await tool.CheckAsync(input, TestContext.CancellationToken));

        var result = (CompareEnvironmentsResult)await tool.RunAsync(input, TestContext.CancellationToken);

        Assert.AreEqual($"1|{InventoryCompareEnvironmentsTool.MaxListed}|True", $"{result.Pairs.Count}|{result.NotCompared.Count}|{result.Truncated}");
        Assert.AreEqual(EnvironmentComparison.NameRule, result.Pairs[0].Rule);
    }

    [TestMethod]
    public async Task TheResultNamesTheFieldsItComparedSoNoDifferencesNeverReadsAsIdentical()
    {
        var json = await CompareJsonAsync(1, new AgentLimits());

        Assert.AreEqual("type,location", string.Join(',', json["comparedFields"]?.AsArray().Select(f => f!.GetValue<string>()) ?? []));
        Assert.IsEmpty(Assert.ContainsSingle(json["pairs"]!.AsArray())!["differences"]!.AsArray());
    }

    [TestMethod]
    public async Task AResultTheByteLimitCutSaysItsOwnListsWereCutToo()
    {
        var json = await CompareJsonAsync(30, new AgentLimits { MaxToolResultBytes = 2048 });

        Assert.IsTrue(json[ToolResultCurator.TruncatedProperty]!.GetValue<bool>());
        Assert.IsTrue(json["truncated"]!.GetValue<bool>());
    }

    private async Task<System.Text.Json.Nodes.JsonObject> CompareJsonAsync(int pairs, AgentLimits limits)
    {
        var reads = new InventoryToolTests.FakeInventoryReads();
        reads.Environments.Add(new("billing", "dev", InventoryToolTests.SubscriptionId, "rg-billing-dev", []));
        reads.Environments.Add(new("billing", "prod", InventoryToolTests.SubscriptionId, "rg-billing-prod", []));
        for (var i = 0; i < pairs; i++)
        {
            reads.AddItem($"app{i:00}-dev", "rg-billing-dev", type: Sites);
            reads.AddItem($"app{i:00}-prod", "rg-billing-prod", type: Sites);
        }

        var tool = new InventoryCompareEnvironmentsTool(reads, new VisibleScopeResolver(new Requests.RequestUser(7, AppRoles.Approver)));
        var input = new CompareEnvironmentsInput("billing", "dev", "prod");
        Assert.IsNull(await tool.CheckAsync(input, TestContext.CancellationToken));
        var curated = new ToolResultCurator(Secrets.ScanAnswers.Scanner(Secrets.ScanAnswers.Finishing), limits).Curate(await tool.RunAsync(input, TestContext.CancellationToken));
        return System.Text.Json.Nodes.JsonNode.Parse(curated)!.AsObject();
    }

    private static ComparedEnvironment Env(string name, string kind, params ComparedResource[] resources) => new(name, kind, resources);

    private static ComparedResource R(int id, string name, string type, string location = "brazilsouth", string? tag = null) => new(id, name, type, location, tag);

    private static string Describe(ComparisonResult result) => string.Join(',', result.NotCompared.OrderBy(n => n.Resource.Ref).Select(n => $"{n.Resource.Ref}:{n.Reason}"));
}
