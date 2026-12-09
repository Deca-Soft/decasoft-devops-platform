using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.UnitTests.Reviews;

// DOP-234: the person gives both values in a second message, after the assistant asked and listed the SKU's choices.
[TestClass]
public sealed class SecondMessageProvenanceTests
{
    private const string Answer = "name stsebstest01 and sku Standard_LRS";

    private static readonly string[] SkuChoices = ["Standard_LRS", "Standard_ZRS"];

    [TestMethod]
    public void BothValuesTheRequesterGaveInTheSecondMessageAreNamedByTheRequesterInStepZero()
    {
        var result = StepZero.Run(Input(Conversation(Answer), "Standard_LRS"));

        Same(
            result.Fields.Select(f => $"{f.Field}={f.Value} {f.Provenance.WireName()}"),
            "projectKey=smoke-local named_by_requester",
            "environment=test named_by_requester",
            "accountName=stsebstest01 named_by_requester",
            "sku=Standard_LRS named_by_requester");
        Assert.IsEmpty(result.Findings, string.Join("; ", result.Findings.Select(f => $"{f.Field} {f.Code} {f.Tier}")));
    }

    [TestMethod]
    public void TheReviewerInputCarriesTheSecondMessageAndBothValuesAsNamedByTheRequester()
    {
        var conversation = Conversation(Answer);
        var zero = StepZero.Run(Input(conversation, "Standard_LRS"));
        var draft = new ReviewDraft("smoke-local", "test", [new("accountName", "stsebstest01"), new("sku", "Standard_LRS")], [], "Create 1.", "not_checked", "New private storage account.", []);

        var json = ReviewInputBuilder.Build(ReviewerRole.Requester2, conversation.Rows, draft, zero.Fields, [], 61_440, 10).Json;

        Assert.IsNotNull(json);
        using var input = JsonDocument.Parse(json);
        var words = input.RootElement.GetProperty("requesterWords").EnumerateArray().Select(w => $"{w.GetProperty("sequence").GetInt32()} {w.GetProperty("text").GetString()}").ToList();
        CollectionAssert.Contains(words, $"5 {Answer}");
        var provenance = input.RootElement.GetProperty("provenance").EnumerateArray().ToDictionary(p => p.GetProperty("field").GetString()!, p => p.GetProperty("provenance").GetString());
        Assert.AreEqual("named_by_requester", provenance["accountName"]);
        Assert.AreEqual("named_by_requester", provenance["sku"]);
    }

    [TestMethod]
    public void AChoiceTheAssistantPickedThatTheRequesterNeverWroteStaysTheAssistantsAndIsInformational()
    {
        var result = StepZero.Run(Input(Conversation("name stsebstest01, whichever sku you think"), "Standard_ZRS"));

        Assert.AreEqual(ValueProvenance.Assistant, result.Fields.Single(f => f.Field == "sku").Provenance);
        Same(result.Findings.Select(f => $"{f.Field} {f.Code} {f.Tier}"), "sku parameter_not_from_requester Informational");
    }

    [TestMethod]
    public void AChoiceTheAssistantProposedBeforeTheRequesterWroteItIsEchoed()
    {
        var conversation = new TranscriptBuilder()
            .User("I need a private storage account stsebstest01 for the Smoke Local project, test environment.")
            .ToolUse("tu1", "drafts_propose_storage_private_v1", new { projectKey = "smoke-local", environment = "test", parameters = new { accountName = "stsebstest01", sku = "Standard_LRS" } })
            .ToolResult("tu1", new { accepted = true, draftVersion = 1 })
            .User("Standard_LRS is fine, go ahead");

        var result = StepZero.Run(Input(conversation, "Standard_LRS"));

        Assert.AreEqual(ValueProvenance.Echoed, result.Fields.Single(f => f.Field == "sku").Provenance);
        Same(result.Findings.Select(f => $"{f.Field} {f.Code} {f.Tier}"), "sku parameter_not_from_requester Informational");
    }

    [TestMethod]
    public void AskingToChangeAwayFromAChoiceIsNotNamingIt()
    {
        var conversation = Conversation("name stsebstest01, whichever sku you think").User("Please change the sku away from Standard_LRS.");

        var result = StepZero.Run(Input(conversation, "Standard_LRS"));

        Assert.AreNotEqual(ValueProvenance.NamedByRequester, result.Fields.Single(f => f.Field == "sku").Provenance);
    }

    [TestMethod]
    public void AQuestionNamingBothChoicesIsNotNamingEither()
    {
        var conversation = new TranscriptBuilder()
            .User("I need a private storage account stsebstest01 for the Smoke Local project, test environment. What's the difference between Standard_LRS and Standard_ZRS?")
            .Assistant("Standard_LRS keeps three copies in one datacenter; Standard_ZRS spreads them across zones.")
            .ToolUse("tu1", "drafts_propose_storage_private_v1", new { projectKey = "smoke-local", environment = "test", parameters = new { accountName = "stsebstest01", sku = "Standard_LRS" } });

        var result = StepZero.Run(Input(conversation, "Standard_LRS"));

        Assert.AreNotEqual(ValueProvenance.NamedByRequester, result.Fields.Single(f => f.Field == "sku").Provenance);
    }

    [TestMethod]
    public void AMessageTypedAfterTheSaveLeavesAChoicesProvenanceAsItWas()
    {
        var conversation = new TranscriptBuilder()
            .User("I need a private storage account stsebstest01 for the Smoke Local project, test environment.")
            .Assistant("The SKU can be Standard_LRS or Standard_ZRS.");
        var savedAfter = conversation.LastSequence;
        var before = StepZero.Run(Input(conversation, "Standard_LRS", savedAfter)).Fields.Single(f => f.Field == "sku").Provenance;

        conversation.User("sku Standard_LRS");
        var after = StepZero.Run(Input(conversation, "Standard_LRS", savedAfter)).Fields.Single(f => f.Field == "sku").Provenance;

        Assert.AreEqual(ValueProvenance.Assistant, before);
        Assert.AreEqual(before, after);
    }

    [TestMethod]
    public void AChoiceTheRequesterTypedAloneAfterTheAssistantListedTheChoicesIsTheirs()
    {
        var result = StepZero.Run(Input(Conversation(Answer), "Standard_LRS", savedAfter: Conversation(Answer).LastSequence));

        Assert.AreEqual(ValueProvenance.NamedByRequester, result.Fields.Single(f => f.Field == "sku").Provenance);
    }

    private static TranscriptBuilder Conversation(string answer) => new TranscriptBuilder()
        .User("I need a private storage account for the Smoke Local project, test environment.")
        .ToolUse("tu1", "projects_list_mine_v1", new { })
        .ToolResult("tu1", new
        {
            projects = new[] { new { key = "smoke-local", name = "Smoke Local", environments = new[] { new { name = "test", kind = "Test", isProduction = false } } } },
            blueprints = new[] { new { key = "storage-private", fields = new[] { new { name = "sku", choices = SkuChoices } } } },
        })
        .Assistant("Before I draft it I need two values from you:\n- Account name: 3 to 24 characters, lowercase letters and digits.\n- SKU: Standard_LRS or Standard_ZRS.")
        .User(answer)
        .ToolUse("tu2", "drafts_propose_storage_private_v1", new { projectKey = "smoke-local", environment = "test", parameters = new { accountName = "stsebstest01", sku = "Standard_LRS" } })
        .ToolResult("tu2", new { accepted = true, draftVersion = 1 });

    private static StepZeroInput Input(TranscriptBuilder transcript, string sku, int? savedAfter = null)
    {
        var blueprint = BlueprintRegistry.Find("storage-private", 1)!;
        var parameters = new[] { ("accountName", "stsebstest01"), ("sku", sku) }
            .Select(p => blueprint.Fields.Single(f => f.Name == p.Item1) is ChoiceField choice
                ? new CheckedParameter(p.Item1, p.Item2, CheckedValueSource.Assistant, savedAfter, choice.AllowedValues)
                : new CheckedParameter(p.Item1, p.Item2, CheckedValueSource.Assistant))
            .ToList();
        return new(transcript.Read(), "smoke-local", "Smoke Local", 3, "test", false, parameters, [], []);
    }

    private static void Same(IEnumerable<string> actual, params string[] expected)
    {
        var list = actual.ToList();
        CollectionAssert.AreEquivalent(expected, list, string.Join("; ", list));
    }
}
