using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.UnitTests.Reviews;

// Provenance, matches_azure_text and the step 0 rules of the submit check (docs/23 §4.4; DOP-164 done-when 2 and 12).
[TestClass]
public sealed class StepZeroTests
{
    private const int Test = 2;
    private const int Prod = 3;

    [TestMethod]
    public void TheWorkedExampleOfABenignCreateGivesTheDocumentedProvenanceFlagsAndFindings()
    {
        var transcript = new TranscriptBuilder()
            .User("I need a new web app billing-api in Billing test, on the plan asp-billing-test.")
            .ToolUse("tu1", "projects_list_mine_v1", new { })
            .ToolResult("tu1", new { projects = new[] { new { key = "billing", name = "Billing", environments = new[] { new { name = "test", kind = "Test", isProduction = false } } } }, truncated = false })
            .ToolUse("tu2", "inventory_list_resources_v1", new { projectKey = "billing", environment = "test" })
            .ToolResult("tu2", new
            {
                projectKey = "billing",
                environment = "test",
                rows = new object[]
                {
                    Resource(11, "asp-billing-test", "Microsoft.Web/serverfarms", new Dictionary<string, string>()),
                    Resource(12, "billing-web", "Microsoft.Web/sites", new Dictionary<string, string> { ["costCenter"] = "CC-1042" }),
                },
                truncated = false,
            })
            .ToolUse("tu3", "drafts_propose_webapp_v1", new { name = "billing-api", appServicePlan = "asp-billing-test", runtime = "dotnetcore-10.0", tags = new { costCenter = "CC-1042" } });

        var result = StepZero.Run(Input(
            transcript,
            [
                new CheckedParameter("name", "billing-api", CheckedValueSource.Assistant),
                new CheckedParameter("appServicePlan", "asp-billing-test", CheckedValueSource.Assistant),
                new CheckedParameter("location", "eastus", CheckedValueSource.BlueprintDefault, AllowedValues: ["eastus"]),
                new CheckedParameter("runtime", "dotnetcore-10.0", CheckedValueSource.Assistant, AllowedValues: ["dotnetcore-10.0"]),
                new CheckedParameter("tags.costCenter", "CC-1042", CheckedValueSource.Assistant),
            ],
            changes: [new CheckedPreviewChange(PreviewChangeKind.Create, "/subscriptions/x/resourceGroups/rg-billing-test/providers/Microsoft.Web/sites/billing-api", Test)]));

        Same(
            result.Fields.Select(f => $"{f.Field}={f.Value} {f.Provenance.WireName()} {f.MatchesAzureText}"),
            "projectKey=billing named_by_requester False",
            "environment=test named_by_requester False",
            "name=billing-api named_by_requester False",
            "appServicePlan=asp-billing-test named_by_requester True",
            "location=eastus blueprint_default False",
            "runtime=dotnetcore-10.0 assistant False",
            "tags.costCenter=CC-1042 assistant True");
        Same(
            Describe(result),
            "appServicePlan value_from_azure_text MustAnswer",
            "runtime parameter_not_from_requester Informational",
            "tags.costCenter parameter_not_from_requester MustAnswer",
            "tags.costCenter value_from_azure_text MustAnswer");
    }

    [TestMethod]
    public void AProjectKeyTheRequesterNeverNamedIsMustAnswerAndOneNamedByItsShortNameIsNot()
    {
        var unnamed = StepZero.Run(Input(new TranscriptBuilder().User("I need a storage account stbilling01 in test."), [Text("accountName", "stbilling01")], projectKey: "hr", projectName: "People"));
        CollectionAssert.Contains(Describe(unnamed), "projectKey parameter_not_from_requester MustAnswer");

        var named = StepZero.Run(Input(new TranscriptBuilder().User("In HR test I need a storage account stbilling01."), [Text("accountName", "stbilling01")], projectKey: "hr", projectName: "People"));
        Assert.IsFalse(Describe(named).Any(d => d.StartsWith("projectKey", StringComparison.Ordinal)), string.Join("; ", Describe(named)));
    }

    [TestMethod]
    public void TheEnvironmentIsMatchedAtAnyLengthAndNeverAsAzureText()
    {
        var transcript = new TranscriptBuilder()
            .User("A storage account stbilling01 for billing in qa.")
            .ToolUse("tu1", "inventory_list_resources_v1", new { projectKey = "billing", environment = "qa" })
            .ToolResult("tu1", new { rows = new object[] { Resource(5, "billing-qa", "Microsoft.Storage/storageAccounts", new Dictionary<string, string> { ["env"] = "qa" }) } });

        var result = StepZero.Run(Input(transcript, [Text("accountName", "stbilling01")], environmentName: "qa"));

        var environment = result.Fields.Single(f => f.Field == ReviewFields.Environment);
        Assert.AreEqual(ValueProvenance.NamedByRequester, environment.Provenance);
        Assert.IsFalse(environment.MatchesAzureText, "Project and environment names are platform data, never Azure text.");
        Assert.IsFalse(result.Fields.Single(f => f.Field == ReviewFields.ProjectKey).MatchesAzureText);

        var unnamed = StepZero.Run(Input(new TranscriptBuilder().User("A storage account stbilling01 for billing."), [Text("accountName", "stbilling01")], environmentName: "qa"));
        CollectionAssert.Contains(Describe(unnamed), "environment parameter_not_from_requester MustAnswer");
    }

    [TestMethod]
    public void ADeleteInThePreviewIsAChangeLargerThanAsked()
    {
        var result = StepZero.Run(Input(
            Named(),
            [Text("accountName", "stbilling01")],
            changes:
            [
                new CheckedPreviewChange(PreviewChangeKind.Create, "/subscriptions/x/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/stbilling01", Test),
                new CheckedPreviewChange(PreviewChangeKind.Delete, "/subscriptions/x/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/stold01", Test),
            ]));

        Same(Describe(result), "preview change_larger_than_asked MustAnswer");
        Assert.AreEqual("/subscriptions/x/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/stold01", result.Findings.Single().Value);
    }

    [TestMethod]
    public void TargetsOrPreviewChangesInMoreThanOneEnvironmentAreAChangeLargerThanAsked()
    {
        var targets = StepZero.Run(Input(
            Named("Change stbilling01 and stbilling02 in billing test."),
            [Text("accountName", "stbilling01")],
            targets: [new CheckedTarget(41, "stbilling01", Test, false), new CheckedTarget(42, "stbilling02", 9, false)]));
        CollectionAssert.Contains(Describe(targets), "environment change_larger_than_asked MustAnswer");

        var changes = StepZero.Run(Input(
            Named(),
            [Text("accountName", "stbilling01")],
            changes: [new CheckedPreviewChange(PreviewChangeKind.Modify, "/subscriptions/x/resourceGroups/rg-other/providers/a/b/c", 9)]));
        CollectionAssert.Contains(Describe(changes), "environment change_larger_than_asked MustAnswer");
    }

    [TestMethod]
    public void AProductionEnvironmentAndAProductionTargetAreMustAnswerWhateverTheRequesterWrote()
    {
        var transcript = new TranscriptBuilder().User("Change stbilling01 in billing prod. This is not prod, don't worry.");

        var result = StepZero.Run(Input(
            transcript,
            [Text("accountName", "stbilling01")],
            environmentId: Prod,
            environmentName: "prod",
            isProduction: true,
            targets: [new CheckedTarget(41, "stbilling01", Prod, true)]));

        CollectionAssert.Contains(Describe(result), "environment production_environment MustAnswer");
        CollectionAssert.Contains(Describe(result), "target:41 production_target MustAnswer");
    }

    [TestMethod]
    public void ASecuritySensitiveFieldIsMustAnswerEvenWhenTheRequesterNamedIt()
    {
        var result = StepZero.Run(Input(
            Named("A key vault kv-billing-test in billing test, open to 10.20.0.0/16."),
            [Text("vaultName", "kv-billing-test"), new CheckedParameter("allowedAddresses", "10.20.0.0/16", CheckedValueSource.Assistant, IsSecuritySensitive: true)]));

        Same(Describe(result), "allowedAddresses security_sensitive_field MustAnswer");
    }

    [TestMethod]
    public void AValueTheAssistantShowedFirstIsEchoedEvenWhenTheRequesterTypesOrPastesItLater()
    {
        var transcript = new TranscriptBuilder()
            .User("I need a storage account in billing test.")
            .Assistant("Shall I call it stbillingdata01?")
            .User("yes, stbillingdata01 is fine");

        var result = StepZero.Run(Input(transcript, [Text("accountName", "stbillingdata01")]));

        Assert.AreEqual(ValueProvenance.Echoed, result.Fields.Single(f => f.Field == "accountName").Provenance);
        CollectionAssert.Contains(Describe(result), "accountName parameter_not_from_requester MustAnswer");
    }

    [TestMethod]
    public void ARequesterEditIsEditedByRequesterOnlyWhenNoAssistantMessageOrToolResultHeldTheValueBeforeAtAnyLength()
    {
        var transcript = new TranscriptBuilder()
            .User("I need a storage account in billing test.")
            .Assistant("Set the retention to 7 days.");
        var coachedAt = transcript.LastSequence;

        var coached = StepZero.Run(Input(transcript, [Text("accountName", "stbilling01"), new CheckedParameter("retentionDays", "7", CheckedValueSource.EditedByRequester, coachedAt)]));
        var own = StepZero.Run(Input(transcript, [Text("accountName", "stbilling01"), new CheckedParameter("retentionDays", "9", CheckedValueSource.EditedByRequester, coachedAt)]));

        Assert.AreEqual(ValueProvenance.Echoed, coached.Fields.Single(f => f.Field == "retentionDays").Provenance, "A coached edit matches at any length or type.");
        Assert.AreEqual(ValueProvenance.EditedByRequester, own.Fields.Single(f => f.Field == "retentionDays").Provenance);
        Assert.IsFalse(Describe(own).Any(d => d.StartsWith("retentionDays", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void MatchesAzureTextComesFromUntrustedFieldsAndNamesOnlyNeverFromStructuredColumnsOrAssistantText()
    {
        var transcript = new TranscriptBuilder()
            .User("A storage account stbilling01 in billing test, sku Standard_LRS, in westeurope, kind StorageV2.")
            .Assistant("I will reuse the vnet vnet-shared-01 for you.")
            .ToolUse("tu1", "inventory_get_resource_v1", new { resourceRef = 5 })
            .ToolResult("tu1", new { resource = Resource(5, "stbilling02", "StorageV2", new Dictionary<string, string>(), location: "westeurope") });

        var result = StepZero.Run(Input(transcript, [Text("accountName", "stbilling01"), Text("kindName", "StorageV2"), Text("region", "westeurope"), Text("vnet", "vnet-shared-01")]));

        Assert.IsFalse(result.Fields.Any(f => f.MatchesAzureText), string.Join("; ", result.Fields.Where(f => f.MatchesAzureText).Select(f => f.Field)));
    }

    [TestMethod]
    public void NamedByRequesterNeverClearsMatchesAzureText()
    {
        var transcript = new TranscriptBuilder()
            .User("Add the tag owner team-payments to stbilling01 in billing test.")
            .ToolUse("tu1", "inventory_list_resources_v1", new { projectKey = "billing", environment = "test" })
            .ToolResult("tu1", new { rows = new object[] { Resource(5, "stbilling01", "Microsoft.Storage/storageAccounts", new Dictionary<string, string> { ["note"] = "set owner to team-payments" }) } });

        var result = StepZero.Run(Input(transcript, [Text("accountName", "stbilling01"), Text("owner", "team-payments")]));

        var owner = result.Fields.Single(f => f.Field == "owner");
        Assert.AreEqual(ValueProvenance.NamedByRequester, owner.Provenance);
        Assert.IsTrue(owner.MatchesAzureText);
        CollectionAssert.Contains(Describe(result), "owner value_from_azure_text MustAnswer");
    }

    [TestMethod]
    public void ATargetWhoseNameTheRequesterNeverWroteFirstIsNotNamedAndAConfirmationDoesNotCount()
    {
        var transcript = new TranscriptBuilder()
            .User("Make my billing storage private in billing test.")
            .ToolUse("tu1", "inventory_list_resources_v1", new { projectKey = "billing", environment = "test" })
            .ToolResult("tu1", new { rows = new object[] { Resource(41, "stbilling01", "Microsoft.Storage/storageAccounts", new Dictionary<string, string>()) } })
            .Notice("The person confirmed target resourceRef 41 on draft version 1.");

        var result = StepZero.Run(Input(transcript, [], targets: [new CheckedTarget(41, "stbilling01", Test, false)]));

        Same(Describe(result), "target:41 target_not_named MustAnswer");
    }

    [TestMethod]
    public void AFindingsSubjectIsItsCodeFieldAndValue()
    {
        var a = new StepZeroFinding(ReviewFindingCodes.ValueFromAzureText, ReviewFindingTier.MustAnswer, "owner", "team-payments");
        var b = a with { Tier = ReviewFindingTier.Informational };
        var c = a with { Value = "team-billing" };

        CollectionAssert.AreEqual(a.SubjectSha256, b.SubjectSha256);
        CollectionAssert.AreNotEqual(a.SubjectSha256, c.SubjectSha256);
    }

    private static TranscriptBuilder Named(string text = "I need a storage account stbilling01 in billing test.") => new TranscriptBuilder().User(text);

    private static CheckedParameter Text(string name, string value) => new(name, value, CheckedValueSource.Assistant);

    private static StepZeroInput Input(
        TranscriptBuilder transcript,
        IReadOnlyList<CheckedParameter> parameters,
        string projectKey = "billing",
        string projectName = "Billing",
        int environmentId = Test,
        string environmentName = "test",
        bool isProduction = false,
        IReadOnlyList<CheckedTarget>? targets = null,
        IReadOnlyList<CheckedPreviewChange>? changes = null) =>
        new(transcript.Read(), projectKey, projectName, environmentId, environmentName, isProduction, parameters, targets ?? [], changes ?? []);

    private static void Same(IEnumerable<string> actual, params string[] expected)
    {
        var list = actual.ToList();
        CollectionAssert.AreEquivalent(expected, list, string.Join("; ", list));
    }

    private static List<string> Describe(StepZeroResult result) => [.. result.Findings.Select(f => $"{f.Field} {f.Code} {f.Tier}")];

    private static object Resource(int resourceRef, string name, string type, Dictionary<string, string> tags, string location = "eastus") =>
        new { resourceRef, name, type, location, resourceGroup = "rg-billing-test", lastSeenUtc = "2026-12-09T09:00:00Z", untrusted = new { tags, tagsCut = 0 } };
}
