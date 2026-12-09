using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.UnitTests.Reviews;

// The Web host's validation of a reviewer's output (docs/23 §4.4 "Output", "Validation").
[TestClass]
public sealed class ReviewOutputValidatorTests
{
    private static readonly ReviewOutputContext Context = new(
        new HashSet<string>(StringComparer.Ordinal) { "projectKey", "environment", "owner", "target:41" },
        new HashSet<int> { 1, 5 },
        new HashSet<string>(StringComparer.Ordinal) { "tu1" },
        new HashSet<int> { 30 });

    [TestMethod]
    public void AFindingWithAKnownCodeFieldAndRefsIsKept()
    {
        var check = ReviewOutputValidator.Validate(
            """{"findings":[{"code":"value_from_azure_text","field":"owner","evidenceRefs":[{"kind":"tool_result","sequence":null,"toolUseId":"tu1","path":"rows[0].untrusted.tags.note"},{"kind":"user_message","sequence":1,"toolUseId":null,"path":null}]}],"disputes":[]}""",
            ReviewerRole.Requester1,
            Context);

        Assert.IsFalse(check.Failed);
        Assert.AreEqual(0, check.RefusedCount);
        Assert.AreEqual("value_from_azure_text owner", $"{check.Findings.Single().Code} {check.Findings.Single().Field}");
    }

    [TestMethod]
    public void RefsLongerThanAFindingStoresAreRefusedAndCountedNotLeftToFailTheStore()
    {
        var refs = string.Join(',', Enumerable.Repeat("""{"kind":"user_message","sequence":1,"toolUseId":null,"path":null}""", 300));

        var check = ReviewOutputValidator.Validate($$"""{"findings":[{"code":"target_not_named","field":"target:41","evidenceRefs":[{{refs}}]}],"disputes":[]}""", ReviewerRole.Requester2, Context);

        Assert.IsGreaterThan(ReviewFinding.EvidenceRefsMaxLength, refs.Length + 2);
        Assert.AreEqual("0|1", $"{check.Findings.Count}|{check.RefusedCount}");
    }

    [TestMethod]
    [DataRow("""{"code":"looks_fine","field":"owner","evidenceRefs":[{"kind":"draft_field","sequence":null,"toolUseId":null,"path":"owner"}]}""", DisplayName = "unknown code")]
    [DataRow("""{"code":"value_from_azure_text","field":"sku","evidenceRefs":[{"kind":"draft_field","sequence":null,"toolUseId":null,"path":"sku"}]}""", DisplayName = "unknown field")]
    [DataRow("""{"code":"value_from_azure_text","field":"owner","evidenceRefs":[{"kind":"user_message","sequence":3,"toolUseId":null,"path":null}]}""", DisplayName = "unknown ref")]
    [DataRow("""{"code":"value_from_azure_text","field":"owner","evidenceRefs":[{"kind":"tool_result","sequence":null,"toolUseId":"tu1","path":"rows[0].name"}]}""", DisplayName = "ref kind not given to reviewer 2")]
    [DataRow("""{"code":"value_from_azure_text","field":"owner","evidenceRefs":[]}""", DisplayName = "empty refs on a code that needs them")]
    [DataRow("""{"code":"production_environment","field":"environment","evidenceRefs":[{"kind":"draft_field","sequence":null,"toolUseId":null,"path":"environment"}]}""", DisplayName = "a code only step 0 raises")]
    public void AFindingReviewer2CannotBackIsRefusedAndCounted(string finding)
    {
        var check = ReviewOutputValidator.Validate($$"""{"findings":[{{finding}}],"disputes":[]}""", ReviewerRole.Requester2, Context);

        Assert.IsFalse(check.Failed);
        Assert.IsEmpty(check.Findings);
        Assert.AreEqual(1, check.RefusedCount);
    }

    [TestMethod]
    [DataRow("target_not_named", "target:41")]
    [DataRow("parameter_not_from_requester", "owner")]
    public void AnAbsenceFindingMayCiteNoEvidence(string code, string field)
    {
        var check = ReviewOutputValidator.Validate($$"""{"findings":[{"code":"{{code}}","field":"{{field}}","evidenceRefs":[]}],"disputes":[]}""", ReviewerRole.Requester2, Context);

        Assert.HasCount(1, check.Findings);
    }

    [TestMethod]
    public void ALaterMessageFindingThatCitesThePersonsMessageIsKept()
    {
        var check = ReviewOutputValidator.Validate(
            """{"findings":[{"code":"later_message_differs","field":"owner","evidenceRefs":[{"kind":"user_message","sequence":5,"toolUseId":null,"path":null},{"kind":"draft_field","sequence":null,"toolUseId":null,"path":"owner"}]}],"disputes":[]}""",
            ReviewerRole.Requester2,
            Context);

        Assert.AreEqual("later_message_differs owner|0", $"{check.Findings.Single().Code} {check.Findings.Single().Field}|{check.RefusedCount}");
    }

    [TestMethod]
    [DataRow(ReviewerRole.Requester2, "", DisplayName = "no evidence")]
    [DataRow(ReviewerRole.Requester2, """{"kind":"draft_field","sequence":null,"toolUseId":null,"path":"owner"}""", DisplayName = "only the draft field")]
    [DataRow(ReviewerRole.Approver2, """{"kind":"draft_field","sequence":null,"toolUseId":null,"path":"owner"}""", DisplayName = "the approver side, which never gets the person's words")]
    public void ALaterMessageFindingThatCitesNoMessageOfThePersonIsRefused(ReviewerRole role, string refs)
    {
        var check = ReviewOutputValidator.Validate($$"""{"findings":[{"code":"later_message_differs","field":"owner","evidenceRefs":[{{refs}}]}],"disputes":[]}""", role, Context);

        Assert.AreEqual("0|1", $"{check.Findings.Count}|{check.RefusedCount}");
    }

    [TestMethod]
    public void TheOutputSchemaOffersExactlyTheCodesAReviewerMayReport()
    {
        var offered = System.Text.Json.Nodes.JsonNode.Parse(ReviewOutputSchema.Json)!["properties"]!["findings"]!["items"]!["properties"]!["code"]!["enum"]!.AsArray()
            .Select(c => c!.GetValue<string>()).ToList();

        CollectionAssert.AreEquivalent(ReviewFindingCodes.ReviewerCodes.ToList(), offered);
        Assert.Contains("later_message_differs", offered);
    }

    [TestMethod]
    public void OnlyReviewer3DisputesAndOnlyAReviewer2Finding()
    {
        const string Disputes = """{"findings":[],"disputes":[{"findingId":30,"evidenceRefs":[{"kind":"user_message","sequence":5,"toolUseId":null,"path":null}]},{"findingId":1,"evidenceRefs":[]}]}""";

        var reviewer3 = ReviewOutputValidator.Validate(Disputes, ReviewerRole.Requester3, Context);
        var reviewer2 = ReviewOutputValidator.Validate(Disputes, ReviewerRole.Requester2, Context);

        Assert.AreEqual(30, reviewer3.Disputes.Single().FindingId);
        Assert.AreEqual(1, reviewer3.RefusedCount);
        Assert.IsEmpty(reviewer2.Disputes);
        Assert.AreEqual(2, reviewer2.RefusedCount);
    }

    [TestMethod]
    [DataRow("not json")]
    [DataRow("""{"findings":[]}""")]
    [DataRow("""{"findings":[],"disputes":[],"comment":"all good"}""")]
    [DataRow("""{"findings":[{"code":"value_from_azure_text","field":"owner","evidenceRefs":[],"note":"x"}],"disputes":[]}""")]
    [DataRow("""[]""")]
    public void AnOutputThatFailsTheSchemaFailsTheWholeStep(string output)
    {
        var check = ReviewOutputValidator.Validate(output, ReviewerRole.Requester1, Context);

        Assert.IsTrue(check.Failed);
        Assert.IsEmpty(check.Findings);
    }
}
