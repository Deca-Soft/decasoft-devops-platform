using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

/// <param name="Renewed">False when the lease was gone: the worker stops at once (docs/23 §6.2 step 4).</param>
public sealed record HeartbeatAnswer(bool Renewed, bool CancelRequested);

internal sealed record TurnLease(AgentTurnStatus Status, Guid? LeaseOwner, int ConversationId, bool CancelRequested);

/// <summary>
/// The checks every Internal Agent API call after claim passes (docs/23 §3 Layer 2), and the heartbeat. Job-only: the caller
/// is the Agents host, acting for the person its verified ticket names.
/// </summary>
public sealed class AgentTurnLeases(IAgentTurnRepository turns, UserSessions sessions, AgentTurnFinish finish, AgentLimits limits, TimeProvider time)
{
    /// <param name="ticket">Null when the ticket could not be read: tampered, expired or missing.</param>
    /// <exception cref="DomainException">
    /// <see cref="AgentErrors.TicketRejected"/> for a ticket of another turn, or whose lease is no longer the turn's;
    /// <see cref="AuthErrorCodes.SessionEnded"/> once the person's sessions ended after the ticket's, the turn then Failed with it.
    /// </exception>
    public Task VerifyAsync(AgentTicket? ticket, int routeTurnId, CancellationToken cancellationToken) =>
        VerifyAsync(ticket, routeTurnId, finishing: false, cancellationToken);

    /// <summary>
    /// As <see cref="VerifyAsync(AgentTicket?, int, CancellationToken)"/>, for a step that starts new work (a model call's reserve, a
    /// tool call): a turn the person asked to stop is refused with <see cref="AgentErrors.StopRequested"/>.
    /// </summary>
    public async Task VerifyToStepAsync(AgentTicket? ticket, int routeTurnId, CancellationToken cancellationToken)
    {
        if (await VerifyAsync(ticket, routeTurnId, finishing: false, cancellationToken).ConfigureAwait(false))
        {
            throw AgentErrors.StopRequestedError();
        }
    }

    /// <summary>
    /// As <see cref="VerifyAsync(AgentTicket?, int, CancellationToken)"/>, but a turn this lease already ended passes too: a
    /// finish whose answer was lost is sent again and answered as the first.
    /// </summary>
    public Task VerifyForFinishAsync(AgentTicket? ticket, int routeTurnId, CancellationToken cancellationToken) =>
        VerifyAsync(ticket, routeTurnId, finishing: true, cancellationToken);

    /// <returns>Whether the person asked the turn to stop.</returns>
    private async Task<bool> VerifyAsync(AgentTicket? ticket, int routeTurnId, bool finishing, CancellationToken cancellationToken)
    {
        if (ticket is null || ticket.Version != AgentTicket.CurrentVersion || ticket.TurnId != routeTurnId)
        {
            throw AgentErrors.TicketRejectedError();
        }

        var lease = await turns.GetAsync(ticket.TurnId, t => new TurnLease(t.Status, t.LeaseOwner, t.ConversationId, t.CancelRequested), cancellationToken).ConfigureAwait(false);
        if (lease is null || lease.LeaseOwner != ticket.LeaseOwner || lease.ConversationId != ticket.ConversationId
            || (lease.Status != AgentTurnStatus.Running && !finishing))
        {
            throw AgentErrors.TicketRejectedError();
        }

        // The cookie's own rule; a turn sent from no session has no session to be open.
        if (ticket.SessionIssuedAtUtc is not { } issued || !await sessions.IsOpenAsync(ticket.UserId, issued, cancellationToken).ConfigureAwait(false))
        {
            if (lease.Status == AgentTurnStatus.Running)
            {
                await finish.FailAsync(ticket, AuthErrorCodes.SessionEnded, cancellationToken).ConfigureAwait(false);
            }

            throw new DomainException(AuthErrorCodes.SessionEnded, DomainErrorKind.Forbidden, "The person's session ended after the turn was sent.");
        }

        return lease.CancelRequested;
    }

    /// <summary>Extends the lease only while it is still valid; Stop reaches the worker through the answer.</summary>
    public async Task<HeartbeatAnswer> HeartbeatAsync(AgentTicket ticket, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        var now = time.GetUtcNow();
        var renewed = await turns.RenewLeaseAsync(ticket.TurnId, ticket.LeaseOwner, now, now + limits.LeaseDuration, cancellationToken).ConfigureAwait(false);
        var cancelRequested = await turns.GetAsync(ticket.TurnId, t => t.CancelRequested, cancellationToken).ConfigureAwait(false);
        return new HeartbeatAnswer(renewed, cancelRequested);
    }
}
