using System.Text.Json;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

/// <param name="Usage">The API's <c>usage</c>, stored as received.</param>
public sealed record CompleteModelCall(string? Role, JsonElement Content, JsonElement? Usage, string? StopReason, string? ServedModel);

/// <param name="Withheld">The message was stored out of context with the withheld notice, and the turn ended with <paramref name="Code"/>.</param>
public sealed record ModelCallCompleted(int Sequence, bool Withheld, string? Code);

internal sealed record StoredModelCall(int Sequence, bool InContext);

/// <summary>
/// <c>complete</c> (docs/23 §4.1, §9, §10): the only way assistant content enters a conversation. One transaction under the
/// turn's fence stores the model call and the message; the same call completed again answers as the first.
/// </summary>
public sealed class AgentModelCallComplete(
    IAgentTurnRepository turns, IConversationRepository conversations, IAuditEntryRepository audit, IUnitOfWork unitOfWork, IModelCallBudget budget, AgentOutputCheck check, TimeProvider time)
{
    /// <exception cref="DomainException">
    /// <see cref="AgentErrors.AppendRefused"/>, audited, for anything but an accepted assistant message;
    /// <see cref="AgentErrors.LeaseLost"/> once the turn ended or another worker holds it.
    /// </exception>
    public async Task<ModelCallCompleted> CompleteAsync(AgentTicket ticket, int sequence, byte attempt, CompleteModelCall command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        ArgumentNullException.ThrowIfNull(command);
        if (sequence < 1 || attempt < 1)
        {
            throw new DomainException(ConversationErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A model call needs a sequence and an attempt from 1.");
        }

        var turnKey = await turns.GetAsync(ticket.TurnId, t => t.CreationKey, cancellationToken).ConfigureAwait(false);
        if (turnKey == Guid.Empty)
        {
            throw AgentErrors.LeaseLostError();
        }

        var reason = check.RefusalReason(command.Role, command.Content, out var content);
        if (reason is null && (command.StopReason?.Length > AgentModelCall.StopReasonMaxLength || command.ServedModel?.Length > AgentModelCall.ModelMaxLength
            || command.Usage?.GetRawText().Length > AgentModelCall.UsageMaxLength))
        {
            reason = AgentOutputCheck.ShapeReason;
        }

        if (reason is not null)
        {
            await RefuseAsync(ticket, AgentMessageGate.DerivedKey(turnKey, $"append_refused/{sequence}/{attempt}"), reason, cancellationToken).ConfigureAwait(false);
        }

        var scan = check.Scan(content!, ticket.TurnId);
        var messageKey = AgentMessageGate.DerivedKey(turnKey, $"complete/{sequence}/{attempt}");
        for (var round = 1; ; round++)
        {
            try
            {
                return await CompleteOnceAsync(ticket, sequence, attempt, command, content!, scan, messageKey, cancellationToken).ConfigureAwait(false);
            }
            catch (DomainException error) when (error.Code is PersistenceErrorCodes.ConcurrencyConflict or PersistenceErrorCodes.DuplicateKey && round < AgentTurnFinish.MaxAttempts)
            {
                // A renewal raised the turn's version, or a repeat of this call committed first: read again.
            }
        }
    }

    private async Task<ModelCallCompleted> CompleteOnceAsync(
        AgentTicket ticket, int sequence, byte attempt, CompleteModelCall command, AssistantContent content, OutputScan scan, Guid messageKey, CancellationToken cancellationToken)
    {
        ModelCallCompleted? completed = null;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                completed = null;
                if (await turns.FindModelCallAsync(ticket.TurnId, sequence, attempt, c => c.Id, ct).ConfigureAwait(false) != 0)
                {
                    completed = await StoredAsync(ticket, messageKey, ct).ConfigureAwait(false);
                    return;
                }

                var turn = await turns.GetForUpdateAsync(ticket.TurnId, ct).ConfigureAwait(false);
                if (turn is null || turn.ConversationId != ticket.ConversationId)
                {
                    throw AgentErrors.LeaseLostError();
                }

                var now = time.GetUtcNow();
                if (scan.Code is { } code)
                {
                    turn.Finish(ticket.LeaseOwner, AgentTurnStatus.Failed, code);
                    audit.Add(AgentAuditEntries.SecretBlocked(
                        AgentMessageGate.DerivedKey(messageKey, AgentAuditEntries.SecretBlockedAction), ticket.UserId, ticket.ConversationId, AgentOutputCheck.ModelOutputWhere, scan.DetectorKinds, now));
                    if (scan.Canary)
                    {
                        var conversation = await conversations.GetForUpdateAsync(ticket.ConversationId, ct).ConfigureAwait(false) ?? throw AgentErrors.LeaseLostError();
                        conversation.CloseForSecretInOutput(now);
                    }
                }
                else
                {
                    turn.RecordWork(ticket.LeaseOwner);
                }

                var request = new ModelCallBudgetRequest(ticket.TurnId, ticket.ConversationId, ticket.UserId, sequence, attempt);
                var usageJson = command.Usage?.GetRawText();
                var settled = await budget.SettleAsync(request, usageJson, command.ServedModel, ct).ConfigureAwait(false);
                turns.AddModelCall(AgentModelCall.Record(
                    ticket.TurnId, sequence, attempt, command.StopReason, command.ServedModel, usageJson,
                    Tokens(command.Usage, "cache_read_input_tokens"), Tokens(command.Usage, "cache_creation_input_tokens"), settled, systemNoticeCode: null, now));
                var messageSequence = await turns.LastSequenceAsync(ticket.ConversationId, ct).ConfigureAwait(false) + 1;
                var withheld = scan.Code is not null;
                conversations.AddMessage(ConversationMessage.Record(
                    messageKey, ticket.ConversationId, messageSequence, MessageRole.Assistant, MessageOrigin.ModelResponse,
                    withheld ? AgentOutputCheck.WithheldContent(scan.Code!) : content.Json, inContext: !withheld, now));
                await unitOfWork.SaveAsync(ct).ConfigureAwait(false);
                completed = new ModelCallCompleted(messageSequence, withheld, scan.Code);
            },
            cancellationToken).ConfigureAwait(false);
        return completed ?? throw new InvalidOperationException("The unit of work returned without running the operation.");
    }

    private async Task<ModelCallCompleted> StoredAsync(AgentTicket ticket, Guid messageKey, CancellationToken cancellationToken)
    {
        var message = await turns.FindMessageAsync(messageKey, m => new StoredModelCall(m.Sequence, m.InContext), cancellationToken).ConfigureAwait(false)
            ?? throw AgentErrors.LeaseLostError();
        var code = message.InContext ? null : await turns.GetAsync(ticket.TurnId, t => t.ErrorCode, cancellationToken).ConfigureAwait(false);
        return new ModelCallCompleted(message.Sequence, !message.InContext, code);
    }

    private async Task RefuseAsync(AgentTicket ticket, Guid key, string reason, CancellationToken cancellationToken)
    {
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                if (await audit.GetByCreationKeyAsync(key, a => a.Id, ct).ConfigureAwait(false) == 0)
                {
                    audit.Add(AgentAuditEntries.AppendRefused(key, ticket.UserId, ticket.ConversationId, ticket.TurnId, reason, time.GetUtcNow()));
                }
            },
            cancellationToken).ConfigureAwait(false);
        throw AgentErrors.AppendRefusedError(reason);
    }

    internal static long Tokens(JsonElement? usage, string name) =>
        usage is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var tokens) && tokens.ValueKind == JsonValueKind.Number
        && tokens.TryGetInt64(out var count) && count >= 0 ? count : 0;
}
