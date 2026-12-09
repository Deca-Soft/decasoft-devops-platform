using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.Application.Conversations.Tools;

internal sealed record ToolCallTurn(byte Attempt, Guid CreationKey, AgentTurnStatus Status, Guid? LeaseOwner, DateTimeOffset? LeaseExpiresAtUtc);

/// <summary>
/// The tool-call endpoint's pipeline (docs/23 §4.1 steps 2 to 11), for the turn's ticket. Job-only: the caller is the Agents
/// host, and the scope comes from the person the ticket names, never from the tool's input.
/// </summary>
public sealed class AgentToolCalls(
    IAgentToolCallRepository calls, IAgentTurnRepository turns, IUnitOfWork unitOfWork, AgentToolCatalog catalog, IEnumerable<IAgentTool> tools, AgentToolRunner runner, AgentToolResults results)
{
    /// <exception cref="DomainException">
    /// <see cref="AgentErrors.LeaseExpired"/> or <see cref="AgentErrors.LeaseLost"/>, changing nothing;
    /// <see cref="AgentErrors.UnknownToolUse"/> for an id the latest assistant message doesn't hold. An id it holds that has a
    /// result returns that result, also once the <see cref="MessageOrigin.ToolResults"/> message is stored.
    /// </exception>
    public async Task<ToolCallAnswer> CallAsync(AgentTicket ticket, string toolUseId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        var turn = await RenewAsync(ticket, cancellationToken).ConfigureAwait(false);
        var latest = await calls.LatestAssistantMessageAsync(ticket.ConversationId, m => new { m.Sequence, m.ContentJson }, cancellationToken).ConfigureAwait(false);
        var uses = latest is null ? [] : AgentToolResults.Parse(latest.ContentJson);
        var use = uses.FirstOrDefault(u => string.Equals(u.Id, toolUseId, StringComparison.Ordinal));
        if (use is null)
        {
            await runner.RecordUnknownToolUseAsync(ticket, turn.Attempt, turn.CreationKey, toolUseId, cancellationToken).ConfigureAwait(false);
            throw AgentErrors.UnknownToolUseError();
        }

        // No check for the ToolResults message: it is stored only once every call of the message has its result.
        if (await calls.FindResultAsync(ticket.ConversationId, use.Id, r => new ToolCallAnswer(r.ResultJson, r.IsError, r.Code), cancellationToken).ConfigureAwait(false) is { } first)
        {
            return first;
        }

        var call = new ToolCallContext(ticket, turn.Attempt, turn.CreationKey, latest!.Sequence, uses);

        if (catalog.Find(use.Name) is not { } registered || tools.FirstOrDefault(t => t.Name == registered.Name && t.Action == registered.Action) is not { } tool)
        {
            return await results.DenyAsync(call, use, AgentErrors.UnknownTool, "No tool has that name.", "unknown_tool", cancellationToken).ConfigureAwait(false);
        }

        if (AgentToolCatalog.Parse(registered, use.InputJson) is not { } input)
        {
            return await results.DenyAsync(call, use, AgentErrors.ToolInputInvalid, "The input does not match the tool's schema.", "schema", cancellationToken).ConfigureAwait(false);
        }

        if (!runner.IsAllowed(tool.Action))
        {
            return await results.DenyAsync(call, use, AuthErrorCodes.Forbidden, "The person may not use this tool.", "forbidden", cancellationToken).ConfigureAwait(false);
        }

        if (await tool.CheckAsync(input, new ToolScope(ticket.ConversationId, ticket.UserId), cancellationToken).ConfigureAwait(false) is { } denial)
        {
            var message = denial.ResultCode == AgentErrors.ToolInputInvalid ? "The input does not match the tool's schema." : "Nothing visible to the person matches that reference.";
            return await results.DenyAsync(call, use, denial.ResultCode, message, denial.LedgerOutcome, cancellationToken).ConfigureAwait(false);
        }

        return await runner.RunAsync(call, use, tool, input, cancellationToken).ConfigureAwait(false);
    }

    // Before anything else, so the call starts with a whole lease ahead of it; an expired lease is refused (docs/23 §6.2 step 3).
    private async Task<ToolCallTurn> RenewAsync(AgentTicket ticket, CancellationToken cancellationToken)
    {
        ToolCallTurn? turn = null;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                var now = runner.Now;
                turn = await turns.GetAsync(ticket.TurnId, t => new ToolCallTurn(t.Attempt, t.CreationKey, t.Status, t.LeaseOwner, t.LeaseExpiresAtUtc), ct).ConfigureAwait(false);
                if (turn is null || turn.Status != AgentTurnStatus.Running || turn.LeaseOwner != ticket.LeaseOwner)
                {
                    throw AgentErrors.LeaseLostError();
                }

                if (turn.LeaseExpiresAtUtc <= now || !await turns.RenewLeaseAsync(ticket.TurnId, ticket.LeaseOwner, now, now + runner.LeaseDuration, ct).ConfigureAwait(false))
                {
                    throw AgentErrors.LeaseExpiredError();
                }
            },
            cancellationToken).ConfigureAwait(false);
        return turn ?? throw new InvalidOperationException("The unit of work returned without running the operation.");
    }
}

/// <summary>Steps 7 to 11 of a call that passed every check: started, run within <see cref="AgentLimits.ToolTimeout"/>, curated, stored.</summary>
public sealed class AgentToolRunner(
    AgentToolResults results, ToolResultCurator curator, IAuditEntryRepository audit, IUnitOfWork unitOfWork, IAuthorizer authorizer, AgentLimits limits, TimeProvider time)
{
    /// <summary>
    /// <see cref="IAuthorizer.IsAllowed"/> for the roles the ticket carries: on the internal API the current user is the
    /// ticket's. A refusal is a tool result the model reads, never an exception.
    /// </summary>
    internal bool IsAllowed(AppAction action) => authorizer.IsAllowed(action);

    internal DateTimeOffset Now => time.GetUtcNow();

    internal TimeSpan LeaseDuration => limits.LeaseDuration;

    public async Task<ToolCallAnswer> RunAsync(ToolCallContext call, StoredToolUse use, IAgentTool tool, object input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(tool);
        try
        {
            if (await results.StartAsync(call, use, limits.MaxToolCallsPerMessage, cancellationToken).ConfigureAwait(false) is { } answered)
            {
                return answered;
            }
        }
        catch (DomainException error) when (error.Code == AgentErrors.LimitRefused)
        {
            return await results.DenyAsync(call, use, AgentErrors.LimitRefused, "The message is over its tool calls.", "limit", cancellationToken).ConfigureAwait(false);
        }

        var scope = new ToolScope(call.Ticket.ConversationId, call.Ticket.UserId);
        object? output = null;
        string? code = null;
        var message = "The tool could not finish.";
        using (var timeout = new CancellationTokenSource(limits.ToolTimeout, time))
        using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token))
        {
            try
            {
                output = await tool.RunAsync(input, scope, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                code = AgentErrors.ToolTimedOut;
                message = "The tool did not finish in time.";
            }
            catch (DomainException error)
            {
                // A stable code and a fixed message: never the exception's text, which may hold Azure's (CLAUDE.md invariant 10).
                code = error.Code;
                message = FixedMessage(error.Code);
            }
        }

        if (code is not null || output is null)
        {
            code ??= AgentErrors.ToolFailed;
            return await results.CompleteAsync(call, use, AgentToolResults.ErrorContent(code, message), isError: true, code, cancellationToken).ConfigureAwait(false);
        }

        if (tool is not IAgentDraftTool draft)
        {
            return await results.CompleteAsync(call, use, curator.Curate(output), isError: false, code: null, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            return await results.CompleteWithWriteAsync(call, use, async ct => curator.Curate(await draft.WriteAsync(output, scope, ct).ConfigureAwait(false)), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (DomainException error) when (error.Code is not (AgentErrors.LeaseLost or PersistenceErrorCodes.DuplicateKey or PersistenceErrorCodes.ConcurrencyConflict))
        {
            // The write was refused and rolled back with its transaction: the call's result says why, and nothing changed.
            return await results.CompleteAsync(call, use, AgentToolResults.ErrorContent(error.Code, FixedMessage(error.Code)), isError: true, error.Code, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static string FixedMessage(string code) =>
        code == DraftErrorCodes.VersionConflict ? "The person changed the draft; call drafts_get_v1." : "The tool could not finish.";

    /// <summary>Step 2's refusal writes only its ledger row: there is no stored call to give a result to (DOP-160 decision 3).</summary>
    internal async Task RecordUnknownToolUseAsync(AgentTicket ticket, byte turnAttempt, Guid turnKey, string toolUseId, CancellationToken cancellationToken)
    {
        if (!ToolIdentifiers.IsToolUseId(toolUseId))
        {
            return;
        }

        try
        {
            await unitOfWork.ExecuteInTransactionAsync(
                ct =>
                {
                    audit.Add(AgentAuditEntries.ToolCall(
                        AgentMessageGate.DerivedKey(turnKey, $"{AgentAuditEntries.ToolCallDeniedAction}/{toolUseId}/{turnAttempt}"),
                        AgentAuditEntries.ToolCallDeniedAction,
                        ticket.UserId,
                        ticket.ConversationId,
                        ticket.TurnId,
                        new AgentToolCallKey(turnAttempt, toolUseId, ToolName: null, ArgumentsSha256: null, ResultSha256: null),
                        "unknown_tool_use",
                        time.GetUtcNow()));
                    return Task.CompletedTask;
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException error) when (error.Code == PersistenceErrorCodes.DuplicateKey)
        {
            // Already audited for this turn attempt (docs/23 §7).
        }
    }
}
