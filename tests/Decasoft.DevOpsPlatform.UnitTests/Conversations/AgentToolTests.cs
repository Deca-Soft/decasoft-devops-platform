using System.Text.Json;
using System.Text.Json.Nodes;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.UnitTests.Requests;
using Decasoft.DevOpsPlatform.UnitTests.Secrets;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Conversations;

[TestClass]
public sealed class AgentToolTests
{
    private const string Canary = "dopcanary-7Q2Z9X4K8M3W5R1T";
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Member = Guid.Parse("7c1d2e3f-0000-4000-8000-000000000007");

    public TestContext TestContext { get; set; } = null!;

    private static AgentToolRegistration[] RealTools => [.. AgentToolServices.Catalog];

    [TestMethod]
    public void TheAgentsHostsCatalogListsExactlyTheToolsTheWebHostRegisters()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection().AddCatalogTools();

        var registered = services.Where(d => d.ServiceType == typeof(AgentToolRegistration)).Select(d => (AgentToolRegistration)d.ImplementationInstance!).ToList();

        CollectionAssert.AreEqual(AgentToolServices.Catalog.ToList(), registered);
    }

    [TestMethod]
    public void TheCatalogRefusesToStartWhenAToolHasNoAuthorizerRow()
    {
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => new AgentToolCatalog([.. RealTools, Peek("inventory_peek_v1", (AppAction)999, typeof(NoInput))]));

        Assert.Contains("no authorizer row", error.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    [DataRow("projects_list_mine_v1", "")]
    [DataRow("blueprints_list_v1", "")]
    [DataRow("inventory_list_resources_v1", "environment,nameContains,pageToken,projectKey,typeFilter")]
    [DataRow("inventory_get_resource_v1", "resourceRef")]
    [DataRow("inventory_resolve_names_v1", "environment,names,projectKey")]
    [DataRow("inventory_compare_environments_v1", "projectKey,sourceEnvironment,targetEnvironment")]
    [DataRow("drafts_get_v1", "")]
    [DataRow("drafts_explain_finding_v1", "findingId")]
    [DataRow("drafts_propose_keyvault_private_v1", "basedOnDraftVersion,environment,openQuestions,parameters,projectKey,summary,targetResourceRefs")]
    public void EachToolsSchemaIsStrictClosedAndRequiresEveryProperty(string name, string properties)
    {
        var definition = new AgentToolCatalog(RealTools).Definitions.Single(d => d.Name == name);

        AssertStrict(definition.InputSchema);
        Assert.IsTrue(definition.Strict);
        Assert.AreEqual(properties, string.Join(',', (definition.InputSchema["properties"]?.AsObject().Select(p => p.Key) ?? []).Order(StringComparer.Ordinal)));
    }

    [TestMethod]
    public void TheCatalogHasTwelveToolsEachWithADescriptionAndCompareSaysWhatItDoesNotCompare()
    {
        var definitions = new AgentToolCatalog(RealTools).Definitions;

        Assert.HasCount(12, definitions);
        Assert.IsTrue(definitions.All(d => !string.IsNullOrWhiteSpace(d.Description)));
        Assert.Contains("not that the resources are identical", definitions.Single(d => d.Name == InventoryCompareEnvironmentsTool.ToolName).Description, StringComparison.Ordinal);
    }

    [TestMethod]
    public void TheRunnerAsksTheAuthorizerNotItsOwnCopyOfTheTable()
    {
        var limits = new AgentLimits();
        var store = new FakeConversationStore();
        var time = new FakeTimeProvider(Now);
        var runner = new AgentToolRunner(
            new AgentToolResults(new FakeToolCalls(), new FakeAgentTurns(), store, store, store, time), new ToolResultCurator(ScanAnswers.Scanner(ScanAnswers.Finishing), limits), store, store, new RefusingAuthorizer(), limits, time);

        Assert.IsFalse(runner.IsAllowed(AppAction.ListBlueprints));
    }

    [TestMethod]
    public void AGeneratedSchemaRequiresAnOptionalPropertyToo()
    {
        var schema = AgentToolCatalog.Schema(typeof(WithOptional));

        AssertStrict(schema);
        Assert.HasCount(2, schema["required"]!.AsArray());
    }

    [TestMethod]
    public void NoToolIsNamedAsAForbiddenActionAndTheCatalogRefusesOneThatIs()
    {
        var catalog = new AgentToolCatalog(RealTools);

        foreach (var definition in catalog.Definitions)
        {
            Assert.IsFalse(AgentToolCatalog.ForbiddenWords.Any(word => definition.Name.Split('_').Contains(word)), definition.Name);
        }

        foreach (var word in AgentToolCatalog.ForbiddenWords)
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => new AgentToolCatalog([Peek($"requests_{word}_v1", AppAction.ListBlueprints, typeof(NoInput))]), word);
        }
    }

    [TestMethod]
    public void NoToolInputFieldCarriesAScriptOrATemplateAndTheCatalogRefusesOneThatDoes()
    {
        foreach (var tool in RealTools)
        {
            Assert.IsFalse(tool.InputType.GetProperties().Any(p => p.Name.Contains("script", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("template", StringComparison.OrdinalIgnoreCase)), tool.Name);
        }

        Assert.ThrowsExactly<InvalidOperationException>(() => new AgentToolCatalog([Peek("drafts_peek_v1", AppAction.ListBlueprints, typeof(WithScript))]));
        Assert.ThrowsExactly<InvalidOperationException>(() => new AgentToolCatalog([Peek("drafts_peek_v1", AppAction.ListBlueprints, typeof(WithTemplate))]));
    }

    [TestMethod]
    public async Task ADomainExceptionFromAToolBecomesAnErrorResultWithItsCodeAndAFixedMessage()
    {
        var calls = new FakeToolCalls();
        var runner = Runner(calls, new AgentLimits());
        var use = new StoredToolUse("toolu_01", "inventory_peek_v1", "{}");

        var answer = await runner.RunAsync(Call(use), use, new StubTool("inventory_peek_v1", AppAction.ListBlueprints, typeof(NoInput)), new NoInput(), TestContext.CancellationToken);

        Assert.AreEqual($"True|inventory.azure_refused", $"{answer.IsError}|{answer.Code}");
        Assert.AreEqual("""{"error":{"code":"inventory.azure_refused","message":"The tool could not finish."}}""", answer.Content);
        Assert.AreEqual(answer.Content, Assert.ContainsSingle(calls.Results).ResultJson);
    }

    [TestMethod]
    public void AStringWithAZeroWidthOrBidiOverrideCharacterComesOutWithoutIt()
    {
        Assert.AreEqual("storagemain", ToolResultCurator.Normalize("storage\u200Bma\u202Ein"));
        Assert.AreEqual("ABC", ToolResultCurator.Normalize("\uFF21\uFF22\uFF23"), "NFKC folds full-width letters.");
    }

    [TestMethod]
    public void ATagValueOver128CharactersIsCutAndSaysHowMuch()
    {
        var cut = ToolText.Cut(new string('v', 130), ToolText.TagValueMaxLength);

        Assert.AreEqual($"{new string('v', 128)}…[truncated 2]", cut);
        Assert.AreEqual("short", ToolText.Cut("short", ToolText.TagValueMaxLength));
    }

    [TestMethod]
    public void AResultOverTheToolResultLimitIsCutToWholeRowsAndSaysSo()
    {
        var curator = new ToolResultCurator(ScanAnswers.Scanner(ScanAnswers.Finishing), new AgentLimits { MaxToolResultBytes = 1024 });

        var json = curator.Curate(new { rows = Enumerable.Range(1, 100).Select(i => new { name = $"resource-{i:000}" }).ToList() });

        var result = JsonNode.Parse(json)!.AsObject();
        Assert.IsLessThanOrEqualTo(1024, System.Text.Encoding.UTF8.GetByteCount(json));
        Assert.IsTrue(result[ToolResultCurator.TruncatedProperty]!.GetValue<bool>());
        Assert.AreEqual("resource-001", result["rows"]![0]!["name"]!.GetValue<string>(), "Rows are dropped from the end.");
    }

    [TestMethod]
    public void ACanaryInAResultValueIsWithheldAndNothingElseChanges()
    {
        var curator = new ToolResultCurator(ScanAnswers.Scanner(ScanAnswers.Finishing, CanarySet.FromValues([Canary])), new AgentLimits());

        var json = curator.Curate(new { name = "stdata01", untrusted = new { tags = new Dictionary<string, string> { ["owner"] = $"team {Canary}", ["env"] = "dev" } } });

        var expected = JsonSerializer.Serialize(new { name = "stdata01", untrusted = new { tags = new { owner = ToolResultCurator.WithheldSecret, env = "dev" } } });
        Assert.AreEqual(expected, json);
    }

    [TestMethod]
    public async Task ProjectsListMineForARequesterListsOnlyMemberProjects()
    {
        var store = Projects();

        var result = (ProjectsResult)await Tool(store, AppRoles.Requester).RunAsync(new NoInput(), TestContext.CancellationToken);

        Assert.AreEqual("billing:Billing:dev/Dev/False", Describe(result));
    }

    [TestMethod]
    public async Task ProjectsListMineForAnApproverListsEveryMappedProject()
    {
        var store = Projects();

        var result = (ProjectsResult)await Tool(store, AppRoles.Approver).RunAsync(new NoInput(), TestContext.CancellationToken);

        Assert.AreEqual("billing:Billing:dev/Dev/False,payroll:Payroll:prod/Prod/True", Describe(result));
    }

    [TestMethod]
    public async Task BlueprintsListGivesEveryRegisteredBlueprintAndStoragePrivateV1WithItsAllowedEnvironmentKinds()
    {
        var result = (BlueprintsResult)await new BlueprintsListTool().RunAsync(new NoInput(), TestContext.CancellationToken);

        CollectionAssert.AreEqual(BlueprintRegistry.All.Select(b => $"{b.Key}.v{b.Version}").ToList(), result.Blueprints.Select(b => $"{b.Key}.v{b.Version}").ToList());
        var blueprint = Assert.ContainsSingle(result.Blueprints.Where(b => b.Key == "storage-private"));
        Assert.AreEqual("storage-private|1|Dev,Test,Prod,Other|accountName,sku", $"{blueprint.Key}|{blueprint.Version}|{string.Join(',', blueprint.AllowedEnvironmentKinds)}|{string.Join(',', blueprint.Parameters.Select(p => p.Name))}");
    }

    [TestMethod]
    public async Task BlueprintsListSummarizesATextPatternAndAnAddressListAsTheBlueprintChecksThem()
    {
        var result = (BlueprintsResult)await new BlueprintsListTool().RunAsync(new NoInput(), TestContext.CancellationToken);

        var sql = Assert.ContainsSingle(result.Blueprints.Where(b => b.Key == "sql-database-private"));
        Assert.AreEqual(
            $"Text of 1 to 63 characters from \"{BlueprintRegistry.LowerCaseLettersDigitsAndHyphens}\". {BlueprintRegistry.NoEdgeHyphenHint}",
            sql.Parameters.Single(p => p.Name == "serverName").Summary);
        Assert.AreEqual(
            $"Up to {BlueprintRegistry.MaxAllowedAddresses} public IPv4 addresses separated by commas, with no spaces. Empty allows none.",
            sql.Parameters.Single(p => p.Name == "allowedAddresses").Summary);
    }

    [TestMethod]
    public void AnAgentLedgerEntryWithAHashThatIsNot32BytesIsRefused()
    {
        var error = Assert.ThrowsExactly<DomainException>(() => AgentAuditEntries.ToolCall(
            Guid.NewGuid(), AgentAuditEntries.ToolCallCompletedAction, 7, 3, 11, new AgentToolCallKey(1, "toolu_01", "projects_list_mine_v1", new byte[31], new byte[32]), "ok", Now));

        Assert.AreEqual("audit.agent_entry_invalid", error.Code);
    }

    private static void AssertStrict(JsonObject schema)
    {
        Assert.IsFalse(schema["additionalProperties"]!.GetValue<bool>());
        var properties = schema["properties"]?.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal).ToList() ?? [];
        var required = schema["required"]?.AsArray().Select(r => r!.GetValue<string>()).Order(StringComparer.Ordinal).ToList() ?? [];
        CollectionAssert.AreEqual(properties, required);
    }

    private static AgentToolRunner Runner(FakeToolCalls calls, AgentLimits limits)
    {
        var store = new FakeConversationStore();
        var time = new FakeTimeProvider(Now);
        var results = new AgentToolResults(calls, new FakeAgentTurns(), store, store, store, time);
        return new AgentToolRunner(results, new ToolResultCurator(ScanAnswers.Scanner(ScanAnswers.Finishing), limits), store, store, new RoleAuthorizer(new SessionUserWithObjectId(Member, AppRoles.Requester)), limits, time);
    }

    private static ToolCallContext Call(StoredToolUse use) =>
        new(new AgentTicket(7, Member, UserRoles.Requester, 3, 11, Guid.NewGuid(), Now, Now.AddMinutes(10)), 1, Guid.NewGuid(), 2, [use]);

    private static FakeRequestStore Projects()
    {
        var store = new FakeRequestStore();
        foreach (var (id, key, name, environment, kind, production) in new[] { (1, "billing", "Billing", "dev", EnvironmentKind.Dev, false), (2, "payroll", "Payroll", "prod", EnvironmentKind.Prod, true) })
        {
            var project = Project.Create(Guid.NewGuid(), key, name);
            FakeRequestStore.SetId(project, id);
            var added = project.AddEnvironment(project.Version, Guid.NewGuid(), environment, Guid.NewGuid(), $"rg-{key}", kind, production);
            FakeRequestStore.SetId(added, id * 10);
            store.Projects.Add(project);
            store.Environments.Add(added);
        }

        store.Members.Add((1, Member));
        return store;
    }

    private static ProjectsListMineTool Tool(FakeRequestStore store, string role) =>
        new(store, store, new VisibleScopeResolver(new SessionUserWithObjectId(Member, role)));

    private static AgentToolRegistration Peek(string name, AppAction action, Type inputType) => new(name, action, inputType, "A tool the catalog must refuse.");

    private static string Describe(ProjectsResult result) =>
        string.Join(',', result.Projects.Select(p => $"{p.Key}:{p.Name}:{string.Join(';', p.Environments.Select(e => $"{e.Name}/{e.Kind}/{e.IsProduction}"))}"));

    private sealed record WithOptional(string Name, string? Filter);

    private sealed record WithScript(string ScriptBody);

    private sealed record WithTemplate(string RawTemplate);

    private sealed class StubTool(string name, AppAction action, Type inputType) : IAgentTool
    {
        public string Name => name;

        public AppAction Action => action;

        public Type InputType => inputType;

        public Task<ToolDenial?> CheckAsync(object input, CancellationToken cancellationToken) => Task.FromResult<ToolDenial?>(null);

        public Task<object> RunAsync(object input, CancellationToken cancellationToken) =>
            throw new DomainException("inventory.azure_refused", DomainErrorKind.Rule, "Azure said: storage account stdata01 key AccountKey=abc is invalid.");
    }

    private sealed class RefusingAuthorizer : IAuthorizer
    {
        public bool IsAllowed(AppAction action) => false;

        public void Demand(AppAction action) => throw new NotSupportedException();
    }

    private sealed class SessionUserWithObjectId(Guid objectId, string role) : Decasoft.DevOpsPlatform.Domain.Abstractions.ICurrentUser
    {
        public int UserId => 7;

        public Guid ObjectId => objectId;

        public IReadOnlyList<string> Roles => [role];

        public DateTimeOffset? SessionIssuedAtUtc => Now.AddHours(-1);
    }
}
