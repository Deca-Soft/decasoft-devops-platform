using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// Tool-call rows against real SQL (docs/23 §4.1, §7): writes run again after a lost commit, and the ledger's natural key.
public sealed partial class AgentChatPersistenceTests
{
    private static readonly StoredToolUse FirstUse = new("toolu_01", BlueprintsListTool.ToolName, "{}");
    private static readonly StoredToolUse SecondUse = new("toolu_02", BlueprintsListTool.ToolName, "{}");

    [TestMethod]
    public async Task AStep10WhoseCommitAnswerWasLostLeavesOneResultAndOneCompletedRow()
    {
        var call = await ToolCallAsync();
        await InScopeAsync<AgentToolResults, ToolCallAnswer?>(results => results.StartAsync(call, FirstUse, 16, TestContext.CancellationToken));

        _commits.LoseNextAnswer();
        var answer = await InScopeAsync<AgentToolResults, ToolCallAnswer>(results => results.CompleteAsync(call, FirstUse, """{"rows":[]}""", false, null, TestContext.CancellationToken));

        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual("""{"rows":[]}""", answer.Content);
        Assert.AreEqual("1|1", await ToolCallRowsAsync());
        Assert.AreEqual(1, await LedgerCountAsync(AgentAuditEntries.ToolCallCompletedAction));
    }

    [TestMethod]
    public async Task ADenialWhoseCommitAnswerWasLostLeavesOneStartOneResultAndOneDeniedRow()
    {
        var call = await ToolCallAsync();

        _commits.LoseNextAnswer();
        var answer = await InScopeAsync<AgentToolResults, ToolCallAnswer>(results =>
            results.DenyAsync(call, FirstUse, AgentErrors.UnknownTool, "No tool has that name.", "unknown_tool", TestContext.CancellationToken));

        Assert.AreEqual(1, _commits.Lost);
        Assert.IsTrue(answer.IsError);
        Assert.AreEqual("1|1", await ToolCallRowsAsync());
        Assert.AreEqual(1, await LedgerCountAsync(AgentAuditEntries.ToolCallDeniedAction));
    }

    [TestMethod]
    public async Task TwoStartsOfOneToolCallInOneTurnAttemptLeaveOneLedgerRowAndASecondAttemptAddsItsOwn()
    {
        var call = await ToolCallAsync();

        await InScopeAsync<AgentToolResults, ToolCallAnswer?>(results => results.StartAsync(call, FirstUse, 16, TestContext.CancellationToken));
        await InScopeAsync<AgentToolResults, ToolCallAnswer?>(results => results.StartAsync(call, FirstUse, 16, TestContext.CancellationToken));
        Assert.AreEqual(1, await LedgerCountAsync(AgentAuditEntries.ToolCallStartedAction));

        await InScopeAsync<AgentToolResults, ToolCallAnswer?>(results => results.StartAsync(call with { TurnAttempt = 2 }, FirstUse, 16, TestContext.CancellationToken));

        Assert.AreEqual(2, await LedgerCountAsync(AgentAuditEntries.ToolCallStartedAction));
        Assert.AreEqual("1|0", await ToolCallRowsAsync());
    }

    [TestMethod]
    public async Task AClaimThatInterruptsATurnWithPendingCallsClosesThemWithNotRun()
    {
        await ToolCallAsync();
        _time.Advance(TimeSpan.FromSeconds(301) + _limits.LeaseDuration);

        await ClaimAsync(Guid.NewGuid());

        var results = await InScopeAsync<PlatformDbContext, List<string>>(async db =>
            (await db.Set<AgentToolCallResult>().OrderBy(r => r.Id).Select(r => new { r.ToolUseId, r.Code }).ToListAsync(TestContext.CancellationToken)).ConvertAll(r => $"{r.ToolUseId}|{r.Code}"));
        Assert.AreEqual($"toolu_01|{AgentErrors.ToolNotRun},toolu_02|{AgentErrors.ToolNotRun}", string.Join(',', results));
        Assert.AreEqual($"1|{MessageOrigin.UserTyped},2|{MessageOrigin.ModelResponse},3|{MessageOrigin.ToolResults}", string.Join(',', await MessagesAsync()));
    }

    private async Task<ToolCallContext> ToolCallAsync()
    {
        await SendAsync(null, Guid.NewGuid(), "What can I draft?");
        var claimed = (await ClaimAsync(Guid.NewGuid()))!;
        await InScopeAsync<AgentModelCallReserve, ModelCallReserved>(reserve => reserve.ReserveAsync(claimed.Ticket, 1, 1, 0, TestContext.CancellationToken));
        var content = JsonSerializer.SerializeToElement(new[] { FirstUse, SecondUse }.Select(u => new { type = "tool_use", id = u.Id, name = u.Name, input = new { } }));
        var completed = await InScopeAsync<AgentModelCallComplete, ModelCallCompleted>(complete =>
            complete.CompleteAsync(claimed.Ticket, 1, 1, new CompleteModelCall("assistant", content, null, "tool_use", "claude-opus-5-5"), TestContext.CancellationToken));
        var turnKey = await InScopeAsync<PlatformDbContext, Guid>(db => db.Set<AgentTurn>().Select(t => t.CreationKey).SingleAsync(TestContext.CancellationToken));
        return new ToolCallContext(claimed.Ticket, 1, turnKey, completed.Sequence, [FirstUse, SecondUse]);
    }

    private Task<string> ToolCallRowsAsync() =>
        InScopeAsync<PlatformDbContext, string>(async db =>
            $"{await db.Set<AgentToolCallStart>().CountAsync(TestContext.CancellationToken)}|{await db.Set<AgentToolCallResult>().CountAsync(TestContext.CancellationToken)}");

    private Task<int> LedgerCountAsync(string action) =>
        InScopeAsync<PlatformDbContext, int>(db => db.Set<AuditEntry>().CountAsync(a => a.Action == action, TestContext.CancellationToken));
}
