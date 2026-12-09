using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;
using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace Decasoft.DevOpsPlatform.Hosts.Web.InternalAgent;

internal sealed record ReviewerOfferBody(string? ReviewerRole, string? PromptVersion, int PromptBytes);

internal sealed record ClaimBody(Guid ClaimKey, string? PromptVersion, int PromptBytes, string? FallbackModels, IReadOnlyList<ReviewerOfferBody>? Reviewers = null);

internal sealed record ContextMessage(int Sequence, string Role, string Origin, string ContentJson);

internal sealed record ClaimAnswer(
    int TurnId, int ConversationId, Guid LeaseOwner, DateTimeOffset LeaseExpiresAtUtc, DateTimeOffset DeadlineUtc, int Attempt, string Ticket,
    IReadOnlyList<ContextMessage> Messages, bool OlderMessages, string Kind, string? ReviewerRole, string? ReviewInput, string? ReviewInputError);

internal sealed record FinishBody(string? Outcome, string? ErrorCode, string? RefusalCategory);

internal sealed record FinishAnswer(string Status, string? ErrorCode);

internal sealed record RefusalAnswer(string Code);

internal sealed record ReserveBody(int AfterSequence);

internal sealed record ReserveAnswer(int MaxTokens, string? SystemNoticeCode, IReadOnlyList<ContextMessage> Messages, bool MoreMessages);

internal sealed record CompleteBody(string? Role, JsonElement Content, JsonElement? Usage, string? StopReason, string? ServedModel);

internal sealed record CompleteAnswer(int Sequence, bool Withheld, string? Code);

internal sealed record ToolCallResponse(string Content, bool IsError);

/// <summary>
/// The turn lifecycle of the Internal Agent API (docs/23 §6.2): claim, then heartbeat and finish, each of these with the
/// ticket the claim gave, in the <see cref="TicketHeader"/> header.
/// </summary>
internal static partial class AgentTurnEndpoints
{
    public const string TicketHeader = "Agent-Ticket";

    private static readonly AgentTurnStatus[] FinishOutcomes =
        [AgentTurnStatus.Completed, AgentTurnStatus.Cancelled, AgentTurnStatus.Refused, AgentTurnStatus.Failed, AgentTurnStatus.TimedOut];

    public static void MapAgentTurns(this RouteGroupBuilder agent)
    {
        agent.MapPost("/turns/claim", ClaimAsync);
        agent.MapPost("/turns/{turnId:int}/heartbeat", HeartbeatAsync);
        agent.MapPost("/turns/{turnId:int}/finish", FinishAsync);
        agent.MapPost("/turns/{turnId:int}/model-calls/{sequence:int}/{attempt:int}/reserve", ReserveAsync);
        agent.MapPost("/turns/{turnId:int}/model-calls/{sequence:int}/{attempt:int}/complete", CompleteAsync);
        agent.MapPost("/turns/{turnId:int}/tool-calls/{toolUseId}", ToolCallAsync);
    }

    private static Task<IResult> ToolCallAsync(
        int turnId,
        string toolUseId,
        [FromHeader(Name = TicketHeader)] string? ticket,
        AgentTickets tickets,
        AgentTurnLeases leases,
        AgentToolCalls toolCalls,
        AgentConversationNotifier notifier,
        OperationUser user,
        CancellationToken cancellationToken) =>
        WithTicketAsync(turnId, ticket, tickets, leases.VerifyToStepAsync, notifier, user, async verified =>
        {
            var answer = await toolCalls.CallAsync(verified, toolUseId, cancellationToken);
            notifier.Publish(verified.ConversationId);
            return Results.Ok(new ToolCallResponse(answer.Content, answer.IsError));
        }, cancellationToken);

    private static Task<IResult> ReserveAsync(
        int turnId,
        int sequence,
        int attempt,
        [FromHeader(Name = TicketHeader)] string? ticket,
        ReserveBody body,
        AgentTickets tickets,
        AgentTurnLeases leases,
        AgentModelCallReserve reserve,
        AgentConversationNotifier notifier,
        OperationUser user,
        CancellationToken cancellationToken) =>
        WithTicketAsync(turnId, ticket, tickets, leases.VerifyToStepAsync, notifier, user, async verified =>
        {
            var reserved = await reserve.ReserveAsync(verified, sequence, Attempt(attempt), body.AfterSequence, cancellationToken);
            return Results.Ok(new ReserveAnswer(reserved.MaxTokens, reserved.SystemNoticeCode, [.. reserved.Messages.Select(Context)], reserved.MoreMessages));
        }, cancellationToken);

    private static Task<IResult> CompleteAsync(
        int turnId,
        int sequence,
        int attempt,
        [FromHeader(Name = TicketHeader)] string? ticket,
        CompleteBody body,
        AgentTickets tickets,
        AgentTurnLeases leases,
        AgentModelCallComplete complete,
        ReviewStepComplete reviewComplete,
        AgentConversationNotifier notifier,
        OperationUser user,
        CancellationToken cancellationToken) =>
        WithTicketAsync(turnId, ticket, tickets, leases.VerifyAsync, notifier, user, async verified =>
        {
            var command = new CompleteModelCall(body.Role, body.Content, body.Usage, body.StopReason, body.ServedModel);
            var completed = await reviewComplete.CompleteIfReviewAsync(verified, sequence, Attempt(attempt), command, cancellationToken)
                ?? await complete.CompleteAsync(verified, sequence, Attempt(attempt), command, cancellationToken);
            notifier.Publish(verified.ConversationId);
            return Results.Ok(new CompleteAnswer(completed.Sequence, completed.Withheld, completed.Code));
        }, cancellationToken);

    // Out of range reads as 0, which the service refuses as invalid.
    private static byte Attempt(int attempt) => attempt is >= 1 and <= byte.MaxValue ? (byte)attempt : (byte)0;

    private static ContextMessage Context(ConversationMessageDto message) => new(message.Sequence, message.Role.ToString(), message.Origin.ToString(), message.ContentJson);

    private static async Task<IResult> ClaimAsync(
        ClaimBody body,
        AgentTurnClaims claims,
        ReviewStepInputs reviewInputs,
        AgentTickets tickets,
        AgentConversationNotifier notifier,
        ILoggerFactory loggers,
        CancellationToken cancellationToken)
    {
        try
        {
            var reviewers = body.Reviewers?.Select(r => new ReviewerPrompt(r?.ReviewerRole ?? "", r?.PromptVersion ?? "", r?.PromptBytes ?? 0)).ToList();
            var claimed = await claims.ClaimAsync(new ClaimRequest(body.ClaimKey, body.PromptVersion ?? "", body.PromptBytes, body.FallbackModels, reviewers), notifier.Publish, cancellationToken);
            if (claimed is null)
            {
                return Results.NoContent();
            }

            var turn = claimed.Turn;
            notifier.Publish(turn.ConversationId);
            var review = await ReviewInputAsync(reviewInputs, turn, loggers, cancellationToken);
            return Results.Ok(new ClaimAnswer(
                turn.TurnId,
                turn.ConversationId,
                turn.LeaseOwner,
                turn.LeaseExpiresAtUtc,
                turn.DeadlineUtc,
                turn.Attempt,
                tickets.Protect(claimed.Ticket),
                review is null ? [.. claimed.Messages.Select(Context)] : [],
                review is null && claimed.OlderMessages,
                review is null ? nameof(AgentTurnKind.Chat) : nameof(AgentTurnKind.Review),
                turn.ReviewerRole,
                review?.Json,
                review?.ErrorCode));
        }
        catch (DomainException error)
        {
            return Refusal(error);
        }
    }

    // The turn is already leased: a fault here must still give the host a code to end the step with, not a 500 that leaves it Running.
    private static async Task<ReviewClaimInput?> ReviewInputAsync(ReviewStepInputs reviewInputs, LeasedTurn turn, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        try
        {
            return await reviewInputs.ForClaimAsync(turn, cancellationToken);
        }
        catch (Exception error) when (error is not DomainException and not OperationCanceledException)
        {
            // The type only: the exception's message could quote the draft the input is built from.
            LogReviewInputUnbuilt(loggers.CreateLogger(typeof(AgentTurnEndpoints)), turn.TurnId, error.GetType().Name);
            return new ReviewClaimInput(null, ReviewErrorCodes.VersionUnreadable);
        }
    }

    [LoggerMessage(EventId = 1, EventName = "ReviewInputUnbuilt", Level = LogLevel.Error, Message = "The review input of turn {TurnId} could not be built ({ExceptionType}); the claim answers it as unreadable.")]
    private static partial void LogReviewInputUnbuilt(ILogger logger, int turnId, string exceptionType);

    private static Task<IResult> HeartbeatAsync(
        int turnId,
        [FromHeader(Name = TicketHeader)] string? ticket,
        AgentTickets tickets,
        AgentTurnLeases leases,
        AgentConversationNotifier notifier,
        OperationUser user,
        CancellationToken cancellationToken) =>
        WithTicketAsync(turnId, ticket, tickets, leases.VerifyAsync, notifier, user, async verified => Results.Ok(await leases.HeartbeatAsync(verified, cancellationToken)), cancellationToken);

    private static Task<IResult> FinishAsync(
        int turnId,
        [FromHeader(Name = TicketHeader)] string? ticket,
        FinishBody body,
        AgentTickets tickets,
        AgentTurnLeases leases,
        AgentTurnFinish finish,
        AgentConversationNotifier notifier,
        OperationUser user,
        CancellationToken cancellationToken) =>
        WithTicketAsync(turnId, ticket, tickets, leases.VerifyForFinishAsync, notifier, user, async verified =>
        {
            if (FinishOutcomes.FirstOrDefault(candidate => candidate.ToString() == body.Outcome) is var outcome && outcome == default)
            {
                return Refusal(AgentErrors.FinishInvalidError());
            }

            var finished = await finish.FinishAsync(verified, new FinishTurn(outcome, body.ErrorCode, body.RefusalCategory), cancellationToken);
            notifier.Publish(verified.ConversationId);
            return Results.Ok(new FinishAnswer(finished.Status.ToString(), finished.ErrorCode));
        }, cancellationToken);

    private static async Task<IResult> WithTicketAsync(
        int turnId,
        string? protectedTicket,
        AgentTickets tickets,
        Func<AgentTicket?, int, CancellationToken, Task> verify,
        AgentConversationNotifier notifier,
        OperationUser user,
        Func<AgentTicket, Task<IResult>> act,
        CancellationToken cancellationToken)
    {
        AgentTicket? ticket = null;
        try
        {
            ticket = tickets.Unprotect(protectedTicket);
            await verify(ticket, turnId, cancellationToken);
            user.SignInForTurn(new TicketUser(ticket!));
            return await act(ticket!);
        }
        catch (DomainException error)
        {
            // The check failed the turn for the ended session: its open chat hears the end.
            if (error.Code == AuthErrorCodes.SessionEnded && ticket is not null)
            {
                notifier.Publish(ticket.ConversationId);
            }

            return Refusal(error);
        }
    }

    // A stable code only, never the exception's text (CLAUDE.md invariant 16).
    private static IResult Refusal(DomainException error) =>
        Results.Json(new RefusalAnswer(error.Code), statusCode: error.Kind switch
        {
            DomainErrorKind.Forbidden => StatusCodes.Status403Forbidden,
            DomainErrorKind.NotFound => StatusCodes.Status404NotFound,
            DomainErrorKind.Conflict => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest,
        });
}
