using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.Application.Conversations.Tools;

public sealed record StoredToolUse(string Id, string Name, string InputJson);

/// <param name="Content">The result as the <c>tool_result</c> block carries it.</param>
public sealed record ToolCallAnswer(string Content, bool IsError, string? Code);

/// <summary>The call being answered: whose, in which turn attempt, and the assistant message that asked for it.</summary>
public sealed record ToolCallContext(AgentTicket Ticket, byte TurnAttempt, Guid TurnKey, int AssistantSequence, IReadOnlyList<StoredToolUse> ToolUses);

internal sealed record StoredResult(string ToolUseId, string ResultJson, bool IsError, string? Code);

/// <summary>
/// The transcript side of tool calls (docs/23 §4.1, §6.1): start and result rows with their ledger entries, each write under
/// the turn's fence, and the <see cref="MessageOrigin.ToolResults"/> message once the last call of an assistant message is answered.
/// </summary>
public sealed class AgentToolResults(
    IAgentToolCallRepository calls, IAgentTurnRepository turns, IConversationRepository conversations, IAuditEntryRepository audit, IUnitOfWork unitOfWork, TimeProvider time)
{
    public const string NotRunText = "Not run: the turn was stopped.";

    private const int MaxRounds = 5;

    /// <returns>The <c>tool_use</c> blocks of an assistant message's stored content, in order.</returns>
    public static IReadOnlyList<StoredToolUse> Parse(string contentJson)
    {
        using var document = JsonDocument.Parse(contentJson);
        return document.RootElement.ValueKind != JsonValueKind.Array ? [] :
        [
            .. document.RootElement.EnumerateArray()
                .Where(b => b.ValueKind == JsonValueKind.Object && b.TryGetProperty("type", out var type) && type.ValueEquals("tool_use"))
                .Select(b => new StoredToolUse(b.GetProperty("id").GetString()!, b.GetProperty("name").GetString()!, b.GetProperty("input").GetRawText())),
        ];
    }

    public static string ErrorContent(string code, string message) =>
        JsonSerializer.Serialize(new { error = new { code, message } }, ToolJson.Options);

    /// <summary>
    /// A call refused before it started (DOP-160 decision 3): the start row if absent, an error result and <c>denied</c>, in
    /// one transaction under the fence; a call already answered returns that answer.
    /// </summary>
    public Task<ToolCallAnswer> DenyAsync(ToolCallContext call, StoredToolUse use, string resultCode, string message, string outcome, CancellationToken cancellationToken) =>
        WriteAsync(call, use, ErrorContent(resultCode, message), isError: true, resultCode, AgentAuditEntries.ToolCallDeniedAction, outcome, cancellationToken);

    /// <summary>Step 10: the result, <c>completed</c> or <c>failed</c> with both hashes, under the fence.</summary>
    public Task<ToolCallAnswer> CompleteAsync(ToolCallContext call, StoredToolUse use, string resultJson, bool isError, string? code, CancellationToken cancellationToken) =>
        WriteAsync(
            call, use, resultJson, isError, code, isError ? AgentAuditEntries.ToolCallFailedAction : AgentAuditEntries.ToolCallCompletedAction, code ?? "ok", cancellationToken);

    /// <summary>
    /// Step 10 for a draft tool: <paramref name="write"/> makes the domain change and returns the result inside the same
    /// transaction as the result row and <c>completed</c>, so a call already answered never runs it again (docs/23 §4.1).
    /// </summary>
    /// <exception cref="DomainException">What <paramref name="write"/> refused, with nothing stored.</exception>
    public Task<ToolCallAnswer> CompleteWithWriteAsync(ToolCallContext call, StoredToolUse use, Func<CancellationToken, Task<string>> write, CancellationToken cancellationToken) =>
        WriteAsync(call, use, string.Empty, isError: false, code: null, AgentAuditEntries.ToolCallCompletedAction, "ok", cancellationToken, write);

    /// <summary>
    /// Step 7: the start row if absent, counted as one tool call of the message, and <c>started</c> once per turn attempt,
    /// committed before the tool runs.
    /// </summary>
    /// <returns>The call's answer when another request already stored it; otherwise null, and the tool may run.</returns>
    /// <exception cref="DomainException"><see cref="AgentErrors.LimitRefused"/> past the tool calls of a message; <see cref="AgentErrors.LeaseLost"/>.</exception>
    public async Task<ToolCallAnswer?> StartAsync(ToolCallContext call, StoredToolUse use, int maxToolCalls, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(use);
        var ticket = call.Ticket;
        for (var round = 1; ; round++)
        {
            try
            {
                ToolCallAnswer? answered = null;
                await unitOfWork.ExecuteInTransactionAsync(
                    async ct =>
                    {
                        answered = await AnswerAsync(ticket.ConversationId, use.Id, ct).ConfigureAwait(false);
                        if (answered is not null)
                        {
                            return;
                        }

                        var now = time.GetUtcNow();
                        if (!await calls.StartExistsAsync(ticket.ConversationId, use.Id, ct).ConfigureAwait(false))
                        {
                            if (!await turns.CountToolCallAsync(ticket.TurnId, ticket.LeaseOwner, now, maxToolCalls, ct).ConfigureAwait(false))
                            {
                                throw await turns.FenceAsync(ticket.TurnId, ticket.LeaseOwner, now, ct).ConfigureAwait(false)
                                    ? AgentErrors.LimitRefusedError(AgentErrors.ToolCallsLimit)
                                    : AgentErrors.LeaseLostError();
                            }

                            calls.AddStart(AgentToolCallStart.Record(ticket.ConversationId, use.Id, ticket.TurnId, use.Name, use.InputJson, now));
                        }
                        else if (!await turns.FenceAsync(ticket.TurnId, ticket.LeaseOwner, now, ct).ConfigureAwait(false))
                        {
                            throw AgentErrors.LeaseLostError();
                        }

                        await AuditOnceAsync(call, use, AgentAuditEntries.ToolCallStartedAction, "ok", resultHash: null, now, ct).ConfigureAwait(false);
                    },
                    cancellationToken).ConfigureAwait(false);
                return answered;
            }
            catch (DomainException error) when (error.Code == PersistenceErrorCodes.DuplicateKey && round < MaxRounds)
            {
                // A repeat of this call wrote the start or the ledger row first: read again.
            }
        }
    }

    /// <summary>
    /// Inside the caller's transaction, once the turn stopped (docs/23 §6.1): every unanswered call of the conversation's
    /// latest assistant message gets its start if absent and "Not run", then the <see cref="MessageOrigin.ToolResults"/> message.
    /// </summary>
    public async Task ClosePendingAsync(int conversationId, int turnId, CancellationToken cancellationToken)
    {
        var latest = await calls.LatestAssistantMessageAsync(conversationId, m => new { m.Sequence, m.ContentJson }, cancellationToken).ConfigureAwait(false);
        if (latest is null || await calls.ToolResultsStoredAsync(conversationId, latest.Sequence, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var uses = Parse(latest.ContentJson);
        if (uses.Count == 0)
        {
            return;
        }

        var now = time.GetUtcNow();
        var answered = (await calls.ListResultsAsync(conversationId, [.. uses.Select(u => u.Id)], r => r.ToolUseId, cancellationToken).ConfigureAwait(false)).ToHashSet(StringComparer.Ordinal);
        foreach (var use in uses.Where(u => !answered.Contains(u.Id)))
        {
            if (!await calls.StartExistsAsync(conversationId, use.Id, cancellationToken).ConfigureAwait(false))
            {
                calls.AddStart(AgentToolCallStart.Record(conversationId, use.Id, turnId, use.Name, use.InputJson, now));
                await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
            }

            calls.AddResult(AgentToolCallResult.Record(conversationId, use.Id, ErrorContent(AgentErrors.ToolNotRun, NotRunText), isError: true, AgentErrors.ToolNotRun, now));
        }

        await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
        await AppendIfAnsweredAsync(conversationId, latest.Sequence, uses, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ToolCallAnswer> WriteAsync(
        ToolCallContext call, StoredToolUse use, string resultJson, bool isError, string? code, string action, string outcome, CancellationToken cancellationToken,
        Func<CancellationToken, Task<string>>? write = null)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(use);
        var ticket = call.Ticket;
        for (var round = 1; ; round++)
        {
            try
            {
                ToolCallAnswer? answer = null;
                await unitOfWork.ExecuteInTransactionAsync(
                    async ct =>
                    {
                        var now = time.GetUtcNow();
                        if (!await turns.FenceAsync(ticket.TurnId, ticket.LeaseOwner, now, ct).ConfigureAwait(false))
                        {
                            throw AgentErrors.LeaseLostError();
                        }

                        answer = await AnswerAsync(ticket.ConversationId, use.Id, ct).ConfigureAwait(false);
                        if (answer is not null)
                        {
                            return;
                        }

                        if (!await calls.StartExistsAsync(ticket.ConversationId, use.Id, ct).ConfigureAwait(false))
                        {
                            calls.AddStart(AgentToolCallStart.Record(ticket.ConversationId, use.Id, ticket.TurnId, use.Name, use.InputJson, now));
                            await unitOfWork.SaveAsync(ct).ConfigureAwait(false);
                        }

                        var content = write is null ? resultJson : await write(ct).ConfigureAwait(false);
                        calls.AddResult(AgentToolCallResult.Record(ticket.ConversationId, use.Id, content, isError, code, now));
                        await AuditOnceAsync(call, use, action, outcome, Hash(content), now, ct).ConfigureAwait(false);
                        await unitOfWork.SaveAsync(ct).ConfigureAwait(false);
                        await AppendIfAnsweredAsync(ticket.ConversationId, call.AssistantSequence, call.ToolUses, ct).ConfigureAwait(false);
                        answer = new ToolCallAnswer(content, isError, code);
                    },
                    cancellationToken).ConfigureAwait(false);
                return answer ?? throw new InvalidOperationException("The unit of work returned without running the operation.");
            }
            catch (DomainException error) when (round < MaxRounds && (error.Code == PersistenceErrorCodes.DuplicateKey || (write is not null && error.Code == PersistenceErrorCodes.ConcurrencyConflict)))
            {
                // The same call answered at once by another request: its result won, and the next round returns it. A draft the
                // person changed meanwhile is read again, and the proposal then meets the version it was based on.
            }
        }
    }

    private async Task<ToolCallAnswer?> AnswerAsync(int conversationId, string toolUseId, CancellationToken cancellationToken) =>
        await calls.FindResultAsync(conversationId, toolUseId, r => new ToolCallAnswer(r.ResultJson, r.IsError, r.Code), cancellationToken).ConfigureAwait(false);

    // The ledger's natural key, one row per tool call, action and turn attempt (docs/23 §7): looked up first, and a race to
    // insert it ends in DuplicateKey, which the caller's next round reads as already audited.
    private async Task AuditOnceAsync(ToolCallContext call, StoredToolUse use, string action, string outcome, byte[]? resultHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var ticket = call.Ticket;
        if (await calls.AuditedAsync(ticket.ConversationId, use.Id, action, call.TurnAttempt, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        audit.Add(AgentAuditEntries.ToolCall(
            AgentMessageGate.DerivedKey(call.TurnKey, $"{action}/{use.Id}/{call.TurnAttempt}"),
            action,
            ticket.UserId,
            ticket.ConversationId,
            ticket.TurnId,
            new AgentToolCallKey(call.TurnAttempt, use.Id, ToolIdentifiers.IsToolName(use.Name) ? use.Name : null, Hash(use.InputJson), resultHash),
            outcome,
            now));
    }

    private async Task AppendIfAnsweredAsync(int conversationId, int assistantSequence, IReadOnlyList<StoredToolUse> uses, CancellationToken cancellationToken)
    {
        if (await calls.ToolResultsStoredAsync(conversationId, assistantSequence, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var results = await calls.ListResultsAsync(conversationId, [.. uses.Select(u => u.Id)], r => new StoredResult(r.ToolUseId, r.ResultJson, r.IsError, r.Code), cancellationToken)
            .ConfigureAwait(false);
        var byId = results.GroupBy(r => r.ToolUseId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        if (uses.Any(u => !byId.ContainsKey(u.Id)))
        {
            return;
        }

        var content = JsonSerializer.Serialize(uses.Select(u => new { type = "tool_result", tool_use_id = u.Id, content = byId[u.Id].ResultJson, is_error = byId[u.Id].IsError }));
        var sequence = await turns.LastSequenceAsync(conversationId, cancellationToken).ConfigureAwait(false) + 1;
        // One key for the step 10 that answers last and for the closing alike: either appends it, once.
        var key = AgentMessageGate.DerivedKey(new Guid(conversationId, 0, 0, new byte[8]), $"tool_results/{assistantSequence}");
        conversations.AddMessage(ConversationMessage.ToolResults(key, conversationId, sequence, assistantSequence, content, time.GetUtcNow()));
        await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    private static byte[] Hash(string json) => SHA256.HashData(Encoding.UTF8.GetBytes(json));
}
