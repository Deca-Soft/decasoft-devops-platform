using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Infrastructure.Claude;

namespace Decasoft.DevOpsPlatform.UnitTests.Reviews;

// The reviewer prompt rules (docs/23 §4.4 "Prompt rules for the reviewers"; DOP-164 done-when 1).
[TestClass]
public sealed class ReviewerPromptTests
{
    [TestMethod]
    public void EveryReviewerPromptWithItsOutputSchemaFitsTheStartUpCap()
    {
        foreach (var role in ReviewerRoles.All)
        {
            Assert.IsLessThanOrEqualTo(ReviewerPrompts.MaxPromptBytes, ReviewerPrompts.PromptBytes(role), role.ToString());
        }
    }

    [TestMethod]
    public void EveryReviewerPromptNamesTheWholeClosedListOfCodesAndItsOwnStep()
    {
        foreach (var role in ReviewerRoles.All)
        {
            var prompt = ReviewerPrompts.SystemPrompt(role);
            foreach (var code in ReviewFindingCodes.All)
            {
                Assert.Contains(code, prompt, $"{role} lacks {code}.");
            }

            Assert.Contains($"You are reviewer {role.Step()} of the {(role.Side() == ReviewSide.Requester ? "requester" : "approver")} side", prompt, role.ToString());
        }
    }

    [TestMethod]
    public void EveryReviewerPromptIsItsOwnText()
    {
        Assert.HasCount(ReviewerRoles.All.Count, ReviewerRoles.All.Select(ReviewerPrompts.SystemPrompt).Distinct(StringComparer.Ordinal));
    }

    [TestMethod]
    public void DocNineLinksTheReviewerPrompts()
    {
        var doc = File.ReadAllText(Path.Combine(Blueprints.BlueprintFiles.RepositoryRoot(), "docs", "09-agent-review-rules.md"));
        Assert.Contains("src/Decasoft.DevOpsPlatform.Infrastructure.Claude/Prompts/Reviewers/", doc);
    }
}
