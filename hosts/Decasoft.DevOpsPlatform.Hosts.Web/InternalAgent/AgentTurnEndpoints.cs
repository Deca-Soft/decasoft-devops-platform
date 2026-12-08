using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Microsoft.AspNetCore.Mvc;

namespace Decasoft.DevOpsPlatform.Hosts.Web.InternalAgent;

internal sealed record ClaimBody(Guid ClaimKey, string? PromptVersion, int PromptBytes, string? FallbackModels);

internal sealed record ContextMessage(int Sequence, string Role, string Origin, string ContentJson);

internal sealed record ClaimAnswer(
    int TurnId, int ConversationId, Guid LeaseOwner, DateTimeOffset LeaseExpiresAtUtc, DateTimeOffset DeadlineUtc, int Attempt, string Ticket,
    IReadOnlyList<ContextMessage> Messages, bool OlderMessages);

internal sealed record FinishBody(string? Outcome, string? ErrorCode, string? RefusalCategory);

internal sealed record FinishAnswer(string Status, string? ErrorCode);

internal sealed record RefusalAnswer(string Code);

/// <summary>
/// The turn lifecycle of the Internal Agent API (docs/23 §6.2): claim, then heartbeat and finish, each of these with the
/// ticket the claim gave, in the <see cref="TicketHeader"/> header.
/// </summary>
internal static class AgentTurnEndpoints
{
    public const string TicketHeader = "Agent-Ticket";

    private static readonly AgentTurnStatus[] FinishOutcomes =
        [AgentTurnStatus.Completed, AgentTurnStatus.Cancelled, AgentTurnStatus.Refused, AgentTurnStatus.Failed, AgentTurnStatus.TimedOut];

    public static void MapAgentTurns(this RouteGroupBuilder agent)
    {
        agent.MapPost("/turns/claim", ClaimAsync);
        agent.MapPost("/turns/{turnId:int}/heartbeat", HeartbeatAsync);
        agent.MapPost("/turns/{turnId:int}/finish", FinishAsync);
    }

    private static async Task<IResult> ClaimAsync(ClaimBody body, AgentTurnClaims claims, AgentTickets tickets, CancellationToken cancellationToken)
    {
        try
        {
            var claimed = await claims.ClaimAsync(new ClaimRequest(body.ClaimKey, body.PromptVersion ?? "", body.PromptBytes, body.FallbackModels), cancellationToken);
            if (claimed is null)
            {
                return Results.NoContent();
            }

            var turn = claimed.Turn;
            return Results.Ok(new ClaimAnswer(
                turn.TurnId,
                turn.ConversationId,
                turn.LeaseOwner,
                turn.LeaseExpiresAtUtc,
                turn.DeadlineUtc,
                turn.Attempt,
                tickets.Protect(claimed.Ticket),
                [.. claimed.Messages.Select(m => new ContextMessage(m.Sequence, m.Role.ToString(), m.Origin.ToString(), m.ContentJson))],
                claimed.OlderMessages));
        }
        catch (DomainException error)
        {
            return Refusal(error);
        }
    }

    private static Task<IResult> HeartbeatAsync(
        int turnId, [FromHeader(Name = TicketHeader)] string? ticket, AgentTickets tickets, AgentTurnLeases leases, OperationUser user, CancellationToken cancellationToken) =>
        WithTicketAsync(turnId, ticket, tickets, leases.VerifyAsync, user, async verified => Results.Ok(await leases.HeartbeatAsync(verified, cancellationToken)), cancellationToken);

    private static Task<IResult> FinishAsync(
        int turnId,
        [FromHeader(Name = TicketHeader)] string? ticket,
        FinishBody body,
        AgentTickets tickets,
        AgentTurnLeases leases,
        AgentTurnFinish finish,
        OperationUser user,
        CancellationToken cancellationToken) =>
        WithTicketAsync(turnId, ticket, tickets, leases.VerifyForFinishAsync, user, async verified =>
        {
            if (FinishOutcomes.FirstOrDefault(candidate => candidate.ToString() == body.Outcome) is var outcome && outcome == default)
            {
                return Refusal(AgentErrors.FinishInvalidError());
            }

            var finished = await finish.FinishAsync(verified, new FinishTurn(outcome, body.ErrorCode, body.RefusalCategory), cancellationToken);
            return Results.Ok(new FinishAnswer(finished.Status.ToString(), finished.ErrorCode));
        }, cancellationToken);

    private static async Task<IResult> WithTicketAsync(
        int turnId,
        string? protectedTicket,
        AgentTickets tickets,
        Func<AgentTicket?, int, CancellationToken, Task> verify,
        OperationUser user,
        Func<AgentTicket, Task<IResult>> act,
        CancellationToken cancellationToken)
    {
        try
        {
            var ticket = tickets.Unprotect(protectedTicket);
            await verify(ticket, turnId, cancellationToken);
            user.SignInForTurn(new TicketUser(ticket!));
            return await act(ticket!);
        }
        catch (DomainException error)
        {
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
