using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// The requester's view of the submit check on real SQL (docs/23 §13; DOP-164 part E).
public sealed partial class ChangeRequestServicePersistenceTests
{
    [TestMethod]
    public async Task TheCheckViewSaysNotStartedThenListsMustAnswerFindingsFirstWithTheirAnswers()
    {
        var draft = await SavedDraftAsync("stview1");
        var before = await CheckViewAsync(draft.RequestId);
        await SucceedPreviewAsync(draft.RequestId, "stview1");
        var chain = await StartCheckAsync(draft.RequestId);
        var running = await CheckViewAsync(draft.RequestId);
        await FinishOutcomesAsync(chain.ChainId, ReviewStepOutcome.Ran, ReviewStepOutcome.Failed);
        var info = await AddFindingAsync(chain.ChainId, ReviewFindingCodes.ParameterNotFromRequester, ReviewFindingTier.Informational, "sku", "Standard_LRS");
        var must = await AddFindingAsync(chain.ChainId, ReviewFindingCodes.ValueFromAzureText, ReviewFindingTier.MustAnswer, "tags", "copied");
        await AnswersAsync(a => a.AnswerAsync(new(Guid.NewGuid(), draft.RequestId, must, "Mine.", false), TestContext.CancellationToken));

        var view = await CheckViewAsync(draft.RequestId);

        Assert.AreEqual($"{SubmitCheckState.NotStarted}|{SubmitCheckState.Running}", $"{before.State}|{running.State}");
        Assert.AreEqual($"{draft.ConversationId}|{draft.ConversationId}", $"{string.Join(',', before.ConversationIds)}|{string.Join(',', view.ConversationIds)}");
        Assert.AreEqual($"{SubmitCheckState.Finished}|True|True|False|2", $"{view.State}|{view.NeedsAcknowledgement}|{view.Unavailable}|{view.CanSubmit}|{string.Join(',', view.NotRun.Select(s => s.Step))}");
        var listed = view.Findings.Where(f => f.FindingId == must || f.FindingId == info).Select(f => $"{f.FindingId}|{f.AnswerKind}|{f.AnswerReason}");
        Assert.AreEqual($"{must}|{ReviewAnswerKind.Reason}|Mine.,{info}||", string.Join(',', listed));
    }

    private Task<SubmitCheckDto> CheckViewAsync(int requestId) =>
        AsAsync<SubmitCheckViews, SubmitCheckDto>(_requesterId, [AppRoles.Requester], v => v.GetAsync(requestId, TestContext.CancellationToken));
}
