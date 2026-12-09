using Decasoft.DevOpsPlatform.Application.Conversations.Agent;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Hosts.Agents;
using Decasoft.DevOpsPlatform.Infrastructure.Claude;

namespace Decasoft.DevOpsPlatform.UnitTests.Agents;

// The reviewer prompt versions the Agents host claims with, and the size bound it checks at start-up (docs/23 §4.4).
[TestClass]
public sealed class ReviewerPromptStampsTests
{
    [TestMethod]
    public void TheHostOffersEveryReviewerRoleOfBothSidesWithItsOwnVersionAndItsPromptAndSchemaBytes()
    {
        var stamps = new ReviewerPromptStamps(new SettingsOnly("""{"model":"opus"}"""), ReviewerPrompts.SystemPrompt);

        var offers = stamps.Offers;

        Assert.AreEqual("Requester1,Requester2,Requester3,Approver1,Approver2,Approver3", string.Join(',', offers.Select(o => o.ReviewerRole)));
        Assert.AreEqual(6, offers.Select(o => o.PromptVersion).Distinct().Count());
        Assert.IsTrue(offers.All(o => o.PromptVersion.Length == 64 && o.PromptVersion.All(Uri.IsHexDigit)));
        Assert.AreEqual(
            string.Join(',', offers.Select(o => ReviewerPrompts.PromptBytes(Enum.Parse<ReviewerRole>(o.ReviewerRole)))),
            string.Join(',', offers.Select(o => o.PromptBytes)));
    }

    [TestMethod]
    public void AChangedEngineSettingOrPromptIsANewVersion()
    {
        var first = new ReviewerPromptStamps(new SettingsOnly("""{"model":"opus"}"""), ReviewerPrompts.SystemPrompt);
        var otherModel = new ReviewerPromptStamps(new SettingsOnly("""{"model":"sonnet"}"""), ReviewerPrompts.SystemPrompt);
        var otherPrompt = new ReviewerPromptStamps(new SettingsOnly("""{"model":"opus"}"""), role => ReviewerPrompts.SystemPrompt(role) + " ");

        Assert.AreNotEqual(first.Version(ReviewerRole.Requester1), otherModel.Version(ReviewerRole.Requester1));
        Assert.AreNotEqual(first.Version(ReviewerRole.Requester1), otherPrompt.Version(ReviewerRole.Requester1));
        Assert.AreEqual(first.Version(ReviewerRole.Requester1), new ReviewerPromptStamps(new SettingsOnly("""{"model":"opus"}"""), ReviewerPrompts.SystemPrompt).Version(ReviewerRole.Requester1));
    }

    [TestMethod]
    public void APromptOverTheBoundStopsTheHostFromStarting()
    {
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => new ReviewerPromptStamps(
            new SettingsOnly("{}"),
            role => role == ReviewerRole.Approver3 ? new string('x', ReviewerPrompts.MaxPromptBytes) : ReviewerPrompts.SystemPrompt(role)));

        Assert.Contains("Approver3", error.Message);
    }

    [TestMethod]
    public void EveryShippedReviewerPromptFitsTheBound()
    {
        Assert.IsTrue(ReviewerRoles.All.All(role => ReviewerPrompts.PromptBytes(role) <= ReviewerPrompts.MaxPromptBytes));
    }

    private sealed class SettingsOnly(string settings) : IReviewModel
    {
        public string SettingsJson => settings;

        public Task<ReviewModelResult> RunReviewAsync(ReviewModelInput input, CancellationToken cancellationToken) =>
            throw new AssertFailedException("A stamp never runs the model.");
    }
}
