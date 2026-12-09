using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// Reserve and complete against real SQL (docs/23 §6.2 step 3, §10): the renewal's conditional UPDATE and complete's fenced insert.
public sealed partial class AgentChatPersistenceTests
{
    [TestMethod]
    public async Task AReserveUnderAValidLeaseExtendsItByALeaseAndRaisesTheVersionOnce()
    {
        var claimed = await SendAndClaimAsync();
        var before = await TurnVersionAsync(claimed.Turn.TurnId);
        _time.Advance(TimeSpan.FromSeconds(100));

        await ReserveAsync(claimed, 1);

        Assert.AreEqual($"{before + 1}|{_time.GetUtcNow() + _limits.LeaseDuration:O}|1", await TurnRenewalAsync(claimed.Turn.TurnId));
    }

    [TestMethod]
    public async Task AReserveAfterTheLeaseExpiredBeforeAnyOtherClaimIsRefusedAndChangesNothing()
    {
        var claimed = await SendAndClaimAsync();
        var before = await TurnRenewalAsync(claimed.Turn.TurnId);
        _time.Advance(_limits.LeaseDuration + TimeSpan.FromSeconds(1));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => ReserveAsync(claimed, 1));

        Assert.AreEqual(AgentErrors.LeaseExpired, error.Code);
        Assert.AreEqual(before, await TurnRenewalAsync(claimed.Turn.TurnId));
    }

    [TestMethod]
    public async Task ACompleteWhoseCommitAnswerWasLostLeavesOneModelCallAndOneMessage()
    {
        var claimed = await SendAndClaimAsync();
        await ReserveAsync(claimed, 1);

        _commits.LoseNextAnswer();
        var completed = await CompleteAsync(claimed, 1, "Here are your projects.");
        var again = await CompleteAsync(claimed, 1, "Here are your projects.");

        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual(completed, again);
        Assert.AreEqual($"{claimed.Turn.TurnId}|1|1", string.Join(',', await ModelCallsAsync()));
        Assert.AreEqual($"1|{MessageOrigin.UserTyped},2|{MessageOrigin.ModelResponse}", string.Join(',', await MessagesAsync()));
    }

    [TestMethod]
    public async Task ACompleteAfterTheTurnEndedIsFencedOutAndStoresNothing()
    {
        var claimed = await SendAndClaimAsync();
        await ReserveAsync(claimed, 1);
        await InScopeAsync<AgentTurnFinish, TurnFinished>(finish => finish.FinishAsync(claimed.Ticket, new FinishTurn(AgentTurnStatus.Completed, null, null), TestContext.CancellationToken));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => CompleteAsync(claimed, 1, "Too late."));

        Assert.AreEqual(AgentErrors.LeaseLost, error.Code);
        Assert.IsEmpty(await ModelCallsAsync());
        Assert.AreEqual($"1|{MessageOrigin.UserTyped}", string.Join(',', await MessagesAsync()));
    }

    [TestMethod]
    public async Task AModelCallCompletedWhileNothingPricesItHasNoSettledCost()
    {
        var claimed = await SendAndClaimAsync();
        await ReserveAsync(claimed, 1);

        await CompleteAsync(claimed, 1, "Done.");

        var settled = await InScopeAsync<PlatformDbContext, List<long?>>(db => db.Set<AgentModelCall>().Select(c => c.SettledMicroUsd).ToListAsync(TestContext.CancellationToken));
        Assert.IsNull(Assert.ContainsSingle(settled));
    }

    private async Task<ClaimedTurn> SendAndClaimAsync()
    {
        await SendAsync(null, Guid.NewGuid(), "List my projects.");
        return (await ClaimAsync(Guid.NewGuid()))!;
    }

    private Task<ModelCallReserved> ReserveAsync(ClaimedTurn claimed, int sequence) =>
        InScopeAsync<AgentModelCallReserve, ModelCallReserved>(reserve => reserve.ReserveAsync(claimed.Ticket, sequence, 1, 0, TestContext.CancellationToken));

    private Task<ModelCallCompleted> CompleteAsync(ClaimedTurn claimed, int sequence, string text)
    {
        var content = JsonSerializer.SerializeToElement(new[] { new { type = "text", text } });
        var usage = JsonSerializer.SerializeToElement(new { input_tokens = 100, output_tokens = 20, cache_read_input_tokens = 50, cache_creation_input_tokens = 10 });
        return InScopeAsync<AgentModelCallComplete, ModelCallCompleted>(complete =>
            complete.CompleteAsync(claimed.Ticket, sequence, 1, new CompleteModelCall("assistant", content, usage, "end_turn", "claude-opus-5-5"), TestContext.CancellationToken));
    }

    private Task<List<string>> ModelCallsAsync() =>
        InScopeAsync<PlatformDbContext, List<string>>(async db =>
            (await db.Set<AgentModelCall>().OrderBy(c => c.Id).Select(c => new { c.TurnId, c.Sequence, c.Attempt }).ToListAsync(TestContext.CancellationToken))
                .ConvertAll(c => $"{c.TurnId}|{c.Sequence}|{c.Attempt}"));

    private Task<string> TurnRenewalAsync(int turnId) =>
        InScopeAsync<PlatformDbContext, string>(async db =>
            (await db.Set<AgentTurn>().Where(t => t.Id == turnId).Select(t => new { t.Version, t.LeaseExpiresAtUtc, t.ModelCalls }).SingleAsync(TestContext.CancellationToken)) is var t
                ? $"{t.Version}|{t.LeaseExpiresAtUtc:O}|{t.ModelCalls}"
                : "");
}
