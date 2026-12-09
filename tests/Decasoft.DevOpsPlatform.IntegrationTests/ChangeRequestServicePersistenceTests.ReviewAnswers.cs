using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// The requester's answers on real SQL (docs/23 §4.4 "The requester's answers"; DOP-164 part E): one answer per finding with its
// ledger entry, a repeat or a lost commit's re-run writing nothing twice, and one acknowledgement of the informational findings.
public sealed partial class ChangeRequestServicePersistenceTests
{
    [TestMethod]
    public async Task AConfirmedReasonIsStoredOnceWithALedgerEntryHoldingItsHashNeverItsText()
    {
        var chain = await FinishedChainAsync("strans1");
        var finding = await AddFindingAsync(chain.ChainId, ReviewFindingCodes.ValueFromAzureText, ReviewFindingTier.MustAnswer, "accountName", "strans1");
        var command = new AnswerFindingCommand(Guid.NewGuid(), chain.RequestId, finding, "I named this account myself.", YesProduction: false);

        await AnswersAsync(a => a.AnswerAsync(command, TestContext.CancellationToken));
        await AnswersAsync(a => a.AnswerAsync(command, TestContext.CancellationToken));

        Assert.AreEqual($"{finding}|{ReviewAnswerKind.Reason}|I named this account myself.|", string.Join(',', await AnswerRowsAsync()));
        var entry = (await LedgerAsync()).Single(a => a.Action == AgentAuditEntries.SubmitCheckAnsweredAction);
        Assert.AreEqual($"{command.CommandKey}|reason|{_requesterId}", $"{entry.CreationKey}|{entry.OutcomeCode}|{entry.ActorUserId}");
        Assert.Contains("\"reasonSha256\":\"", entry.ChangeJson!);
        Assert.DoesNotContain("named this account", entry.ChangeJson!);
        Assert.IsNull(entry.ChangeRequestId, "The request's history lists request actions only.");
    }

    [TestMethod]
    public async Task AnAnswerWhoseCommitAnswerWasLostIsStoredOnce()
    {
        var chain = await FinishedChainAsync("strans2");
        var finding = await AddFindingAsync(chain.ChainId, ReviewFindingCodes.ValueFromAzureText, ReviewFindingTier.MustAnswer, "accountName", "strans2");
        var command = new AnswerFindingCommand(Guid.NewGuid(), chain.RequestId, finding, "Mine.", YesProduction: false);

        _commits.LoseNextAnswer();
        await AnswersAsync(a => a.AnswerAsync(command, TestContext.CancellationToken));

        Assert.AreEqual(1, _commits.Lost);
        Assert.HasCount(1, await AnswerRowsAsync());
        Assert.AreEqual(1, (await LedgerAsync()).Count(a => a.Action == AgentAuditEntries.SubmitCheckAnsweredAction));
    }

    [TestMethod]
    public async Task ADifferentSecondAnswerAProductionFindingsReasonAndAnAnswerWhileTheChainRunsAreRefused()
    {
        var chain = await FinishedChainAsync("strans3");
        var finding = await AddFindingAsync(chain.ChainId, ReviewFindingCodes.ValueFromAzureText, ReviewFindingTier.MustAnswer, "accountName", "strans3");
        var production = await AddFindingAsync(chain.ChainId, ReviewFindingCodes.ProductionEnvironment, ReviewFindingTier.MustAnswer, "environment", "prod");
        await AnswersAsync(a => a.AnswerAsync(new(Guid.NewGuid(), chain.RequestId, finding, "Mine.", false), TestContext.CancellationToken));

        var second = await CodeAsync(() => AnswersAsync(a => a.AnswerAsync(new(Guid.NewGuid(), chain.RequestId, finding, "Another.", false), TestContext.CancellationToken)));
        var typed = await CodeAsync(() => AnswersAsync(a => a.AnswerAsync(new(Guid.NewGuid(), chain.RequestId, production, "Yes it is.", false), TestContext.CancellationToken)));
        await AnswersAsync(a => a.AnswerAsync(new(Guid.NewGuid(), chain.RequestId, production, null, YesProduction: true), TestContext.CancellationToken));
        await SqlAsync($"DELETE FROM [ReviewStepOutcomes] WHERE [ChainId] = {chain.ChainId} AND [Step] = 3;");
        var running = await CodeAsync(() => AnswersAsync(a => a.AnswerAsync(new(Guid.NewGuid(), chain.RequestId, finding, "Mine.", false), TestContext.CancellationToken)));

        Assert.AreEqual($"{ReviewErrorCodes.AlreadyAnswered}|{ReviewErrorCodes.ProductionNeedsButton}|{AgentErrors.ReviewRunning}", $"{second}|{typed}|{running}");
        Assert.AreEqual(
            $"{finding}|{ReviewAnswerKind.Reason}|Mine.|,{production}|{ReviewAnswerKind.ProductionConfirmed}||",
            string.Join(',', await AnswerRowsAsync()));
    }

    [TestMethod]
    public async Task TheInformationalFindingsAreAcknowledgedOnceWithTheirCount()
    {
        var chain = await FinishedChainAsync("strans4");
        await AddFindingAsync(chain.ChainId, ReviewFindingCodes.ParameterNotFromRequester, ReviewFindingTier.Informational, "accountName", "strans4");
        await AddFindingAsync(chain.ChainId, ReviewFindingCodes.ParameterNotFromRequester, ReviewFindingTier.Informational, "location", "eastus");
        var command = new AcknowledgeFindingsCommand(Guid.NewGuid(), chain.RequestId, chain.ChainId);

        await AnswersAsync(a => a.AcknowledgeAsync(command, TestContext.CancellationToken));
        await AnswersAsync(a => a.AcknowledgeAsync(command with { CommandKey = Guid.NewGuid() }, TestContext.CancellationToken));
        var stale = await CodeAsync(() => AnswersAsync(a => a.AcknowledgeAsync(command with { ChainId = chain.ChainId + 1000 }, TestContext.CancellationToken)));

        Assert.AreEqual(1, await InScopeAsync<PlatformDbContext, int>(db => db.Set<ReviewInformationalAck>().CountAsync(TestContext.CancellationToken)));
        var entry = (await LedgerAsync()).Single(a => a.Action == AgentAuditEntries.SubmitCheckInformationalAckAction);
        Assert.Contains("\"count\":2", entry.ChangeJson!);
        Assert.AreEqual(ReviewErrorCodes.AnswerInvalid, stale);
    }

    private async Task<(int ChainId, int ConversationId, int RequestId)> FinishedChainAsync(string accountName)
    {
        var chain = await ChainAtStep0Async(accountName);
        await SqlAsync($"UPDATE [AgentTurns] SET [Status] = N'{AgentTurnStatus.Interrupted}' WHERE [ChainId] = {chain.ChainId} AND [Status] = N'{AgentTurnStatus.Queued}';");
        await InScopeAsync<PlatformDbContext>(db =>
        {
            for (var step = 1; step <= 2; step++)
            {
                db.Add(ReviewStepOutcomeRecord.Record(chain.ChainId, new StepEnd(step, ReviewStepOutcome.Ran, null), new string('a', 64), 0, 0, _time.GetUtcNow()));
            }

            db.Add(ReviewStepOutcomeRecord.Record(chain.ChainId, new StepEnd(3, ReviewStepOutcome.NotNeeded, null), null, 0, 0, _time.GetUtcNow()));
            return db.SaveChangesAsync(TestContext.CancellationToken);
        });
        return chain;
    }

    private async Task<int> AddFindingAsync(int chainId, string code, ReviewFindingTier tier, string field, string value)
    {
        var finding = ReviewFinding.Record(chainId, 0, code, tier, field, ReviewSubject.Hash(code, field, value), "[]");
        await InScopeAsync<PlatformDbContext>(db =>
        {
            db.Add(finding);
            return db.SaveChangesAsync(TestContext.CancellationToken);
        });
        return finding.Id;
    }

    private Task AnswersAsync(Func<SubmitCheckAnswers, Task> operation) =>
        AsUserAsync(_requesterId, [AppRoles.Requester], services => operation(services.GetRequiredService<SubmitCheckAnswers>()));

    private Task<List<string>> AnswerRowsAsync() =>
        InScopeAsync<PlatformDbContext, List<string>>(async db =>
            (await db.Set<ReviewFindingAnswer>().OrderBy(a => a.Id).ToListAsync(TestContext.CancellationToken))
                .ConvertAll(a => $"{a.FindingId}|{a.Kind}|{a.Reason}|{a.CarriedFromAnswerId}"));
}
