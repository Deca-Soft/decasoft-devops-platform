using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.UnitTests.Conversations;

// docs/23 §4.2 "Drafts" and "The model can never confirm a target".
[TestClass]
public sealed class ConversationDraftTests
{
    private const int Owner = 7;
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void AProposalBasedOnAnOlderDraftVersionIsAConflictAndChangesNothing()
    {
        var conversation = Open();
        conversation.ProposeDraft(0, Proposal(), Now);
        conversation.ProposeDraft(1, Proposal(summary: "Second."), Now);
        var before = (conversation.DraftVersion, conversation.DraftJson, conversation.Version);

        var error = Assert.ThrowsExactly<DomainException>(() => conversation.ProposeDraft(1, Proposal(summary: "Stale."), Now));

        Assert.AreEqual($"{DraftErrorCodes.VersionConflict}|{DomainErrorKind.Conflict}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual(before, (conversation.DraftVersion, conversation.DraftJson, conversation.Version));
    }

    [TestMethod]
    public void TheFirstProposalIsVersionOneWithEveryTargetAwaitingConfirmation()
    {
        var conversation = Open();

        Assert.AreEqual(1, conversation.ProposeDraft(0, Proposal(targets: [4812, 4813]), Now));

        Assert.AreEqual("4812:False,4813:False", Targets(conversation));
    }

    [TestMethod]
    [DataRow("parameter")]
    [DataRow("targets")]
    [DataRow("environment")]
    [DataRow("blueprint")]
    public void ANewVersionThatChangesTheTargetSetOrAParameterClearsEveryConfirmation(string change)
    {
        var conversation = Confirmed(4812, 4813);

        var next = change switch
        {
            "parameter" => Proposal(targets: [4812, 4813], accountName: "billingdata02"),
            "targets" => Proposal(targets: [4812]),
            "environment" => Proposal(targets: [4812, 4813], environmentId: 21),
            _ => Proposal(targets: [4812, 4813], blueprintKey: "keyvault-private"),
        };
        conversation.ProposeDraft(1, next, Now);

        Assert.IsFalse(conversation.Draft!.Targets.Any(t => t.IsConfirmed), Targets(conversation));
    }

    [TestMethod]
    public void ANewVersionThatChangesOnlyTheSummaryOrTheQuestionsKeepsTheConfirmations()
    {
        var conversation = Confirmed(4812, 4813);

        conversation.ProposeDraft(1, Proposal(targets: [4813, 4812], summary: "Reworded.", questions: ["Which plan?"]), Now);

        Assert.AreEqual("4812:True,4813:True", Targets(conversation));
        Assert.AreEqual("Reworded.|Which plan?", $"{conversation.Draft!.Summary}|{string.Join(',', conversation.Draft.OpenQuestions)}");
    }

    [TestMethod]
    public void AConfirmationBindsToTheDraftVersionAndThePersonAndRepeatingItChangesNothing()
    {
        var conversation = Open();
        conversation.ProposeDraft(0, Proposal(targets: [4812]), Now);

        Assert.IsTrue(conversation.ConfirmDraftTarget(1, 4812, Owner, Now));
        var version = conversation.Version;
        Assert.IsFalse(conversation.ConfirmDraftTarget(1, 4812, Owner, Now));

        Assert.AreEqual(new DraftTarget(4812, 1, Owner), Assert.ContainsSingle(conversation.Draft!.Targets));
        Assert.AreEqual(version, conversation.Version);
    }

    [TestMethod]
    public void AConfirmationOnAnOlderDraftVersionOrByAnotherPersonIsRefused()
    {
        var conversation = Open();
        conversation.ProposeDraft(0, Proposal(targets: [4812]), Now);
        conversation.ProposeDraft(1, Proposal(targets: [4812], accountName: "billingdata02"), Now);

        Assert.AreEqual(DraftErrorCodes.VersionConflict, Assert.ThrowsExactly<DomainException>(() => conversation.ConfirmDraftTarget(1, 4812, Owner, Now)).Code);
        Assert.AreEqual(ConversationErrorCodes.NotFound, Assert.ThrowsExactly<DomainException>(() => conversation.ConfirmDraftTarget(2, 4812, Owner + 1, Now)).Code);
        Assert.AreEqual(DraftErrorCodes.TargetNotFound, Assert.ThrowsExactly<DomainException>(() => conversation.ConfirmDraftTarget(2, 9999, Owner, Now)).Code);
    }

    [TestMethod]
    public void AClosedConversationTakesNoProposalAndNoConfirmation()
    {
        var conversation = Open();
        conversation.ProposeDraft(0, Proposal(targets: [4812]), Now);
        conversation.CloseForSecretInOutput(Now);

        Assert.AreEqual(AgentErrors.ConversationClosed, Assert.ThrowsExactly<DomainException>(() => conversation.ProposeDraft(1, Proposal(), Now)).Code);
        Assert.AreEqual(AgentErrors.ConversationClosed, Assert.ThrowsExactly<DomainException>(() => conversation.ConfirmDraftTarget(1, 4812, Owner, Now)).Code);
    }

    [TestMethod]
    public void ADraftOverItsLimitsIsRefused()
    {
        var conversation = Open();

        Assert.AreEqual(DraftErrorCodes.Invalid, Assert.ThrowsExactly<DomainException>(() => conversation.ProposeDraft(0, Proposal(summary: new string('a', 501)), Now)).Code);
        Assert.AreEqual(DraftErrorCodes.Invalid, Assert.ThrowsExactly<DomainException>(() => conversation.ProposeDraft(0, Proposal(targets: [.. Enumerable.Range(1, 11)]), Now)).Code);
        Assert.AreEqual(0, conversation.DraftVersion);
    }

    [TestMethod]
    public void SavingRecordsTheRequestAndBindsTheConversationToIt()
    {
        var conversation = Open();
        conversation.ProposeDraft(0, Proposal(), Now);

        conversation.RecordDraftSaved(1, changeRequestId: 31, requestVersion: 1, requestVersionAfter: 4, Owner);

        Assert.AreEqual("31|4", $"{conversation.DraftChangeRequestId}|{conversation.DraftRequestExpectedVersion}");
        Assert.AreEqual(new DraftSaved(1, 31, 1), conversation.Draft!.Saved);
        Assert.AreEqual(DraftErrorCodes.RequestMismatch, Assert.ThrowsExactly<DomainException>(() => conversation.RecordDraftSaved(1, 32, 1, 4, Owner)).Code);
    }

    [TestMethod]
    public void AConversationForARequestStartsBoundToIt()
    {
        var conversation = Conversation.StartForRequest(Guid.NewGuid(), Owner, 31, requestVersion: 6, Now);

        Assert.AreEqual($"31|6|0|{ConversationStatus.Open}", $"{conversation.DraftChangeRequestId}|{conversation.DraftRequestExpectedVersion}|{conversation.DraftVersion}|{conversation.Status}");
    }

    internal static DraftProposal Proposal(
        IReadOnlyList<int>? targets = null, string accountName = "billingdata01", string summary = "A storage account for billing.", IReadOnlyList<string>? questions = null,
        int environmentId = 20, string blueprintKey = "storage-private") =>
        new(
            blueprintKey,
            1,
            2,
            environmentId,
            "billing",
            "dev",
            false,
            [new DraftParameter("accountName", accountName, DraftValueSource.Assistant), new DraftParameter("sku", "Standard_LRS", DraftValueSource.Assistant)],
            targets ?? [],
            summary,
            questions ?? []);

    private static Conversation Open() => Conversation.Start(Guid.NewGuid(), Owner, Now);

    private static Conversation Confirmed(params int[] targets)
    {
        var conversation = Open();
        conversation.ProposeDraft(0, Proposal(targets: targets), Now);
        foreach (var target in targets)
        {
            conversation.ConfirmDraftTarget(1, target, Owner, Now);
        }

        return conversation;
    }

    private static string Targets(Conversation conversation) =>
        string.Join(',', conversation.Draft!.Targets.OrderBy(t => t.ResourceRef).Select(t => $"{t.ResourceRef}:{t.IsConfirmed}"));
}
