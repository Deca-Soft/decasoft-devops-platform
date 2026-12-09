using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// Each finding shows its field's value and links to the requester's own message it refers to (docs/23 §13).
public sealed partial class ChangeRequestServicePersistenceTests
{
    [TestMethod]
    public async Task TheCheckViewShowsEachFindingsValueAndTheMessageOfTheOwnersConversationItCites()
    {
        var draft = await SavedDraftAsync("stsrc01", typed: "I need a storage account stsrc01 in billing dev.");
        await SucceedPreviewAsync(draft.RequestId, "stsrc01");
        var chain = await StartCheckAsync(draft.RequestId);
        var cited = ReviewFinding.Record(
            chain.ChainId, 1, ReviewFindingCodes.ChangeLargerThanAsked, ReviewFindingTier.MustAnswer, "accountName",
            ReviewSubject.Hash(ReviewFindingCodes.ChangeLargerThanAsked, "accountName", "stsrc01"),
            """[{"kind":"user_message","sequence":1,"toolUseId":null,"path":null}]""");
        await InScopeAsync<PlatformDbContext>(db =>
        {
            db.Add(cited);
            return db.SaveChangesAsync(TestContext.CancellationToken);
        });

        var view = await CheckViewAsync(draft.RequestId);

        var listed = Assert.ContainsSingle(view.Findings.Where(f => f.FindingId == cited.Id));
        Assert.AreEqual($"stsrc01|1|{draft.PublicId}", $"{listed.Value}|{listed.MessageSequence}|{view.ConversationPublicId}");
        Assert.IsFalse(string.IsNullOrEmpty(view.Findings.Single(f => f.Step == 0 && f.Field == "sku").Value), "Step 0's finding shows the draft's value.");
    }
}
