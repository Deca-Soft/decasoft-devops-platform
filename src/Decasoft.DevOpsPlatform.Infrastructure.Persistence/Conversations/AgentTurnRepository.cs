using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Conversations;

// Each bulk statement re-checks its condition on the rows it locks: the ids it read first may have changed since.
internal sealed class AgentTurnRepository(PlatformDbContext db) : IAgentTurnRepository
{
    private const int TakeCandidates = 5;

    // Found by text: a property named untrusted at any depth, as a compact serializer writes it. A string value escapes its
    // quotes, so it can't produce the match; a property name, such as a tag key, can.
    private const string UntrustedProperty = "\"untrusted\":";

    public Task<int?> FindReviewRequesterAsync(int turnId, CancellationToken cancellationToken) =>
        db.Set<AgentTurn>()
            .AsNoTracking()
            .Where(t => t.Id == turnId)
            .Join(db.Set<ReviewChain>(), t => t.ChainId, c => (int?)c.Id, (t, c) => c.ChangeRequestId)
            .Join(db.Set<ChangeRequest>(), id => id, r => r.Id, (id, r) => (int?)r.RequesterUserId)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<LeasedTurn?> FindLeasedAsync(Guid claimKey, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        var now = nowUtc.ToUniversalTime();
        return db.Set<AgentTurn>()
            .AsNoTracking()
            .Where(t => t.LeaseOwner == claimKey && t.Status == AgentTurnStatus.Running && t.LeaseExpiresAtUtc > now)
            .Join(db.Set<Conversation>(), t => t.ConversationId, c => c.Id, (t, c) => new { Turn = t, c.OwnerUserId })
            // A review step runs for whoever started its chain: the approver on the approver side (docs/23 §4.4 "Ticket").
            .Select(tc => new
            {
                tc.Turn,
                UserId = tc.Turn.ChainId == null
                    ? tc.OwnerUserId
                    : db.Set<ReviewChain>().Where(r => r.Id == tc.Turn.ChainId).Select(r => r.StartedByUserId).First(),
            })
            .Join(db.Set<User>(), tc => tc.UserId, u => u.Id, (tc, u) => new LeasedTurn(
                tc.Turn.Id,
                tc.Turn.ConversationId,
                tc.UserId,
                u.ObjectId,
                tc.Turn.SenderRoles,
                tc.Turn.SenderSessionIssuedAtUtc,
                claimKey,
                tc.Turn.LeaseExpiresAtUtc!.Value,
                tc.Turn.DeadlineUtc,
                tc.Turn.Attempt,
                tc.Turn.ChainId,
                tc.Turn.ReviewerRole))
            .FirstOrDefaultAsync(cancellationToken);
    }

    public Task<bool> PromptVersionExistsAsync(string promptVersion, CancellationToken cancellationToken) =>
        db.Set<AgentPromptVersion>().AnyAsync(p => p.PromptVersion == promptVersion, cancellationToken);

    public void AddPromptVersion(AgentPromptVersion promptVersion) => db.Set<AgentPromptVersion>().Add(promptVersion);

    public async Task MarkPromptVersionClaimedAsync(string promptVersion, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        var now = nowUtc.ToUniversalTime();
        await db.Set<AgentPromptVersion>()
            .Where(p => p.PromptVersion == promptVersion && (p.LastClaimUtc == null || p.LastClaimUtc < now))
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.LastClaimUtc, now), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<int>> RetireConversationsAsync(string role, DateTimeOffset idleSinceUtc, int maxCount, CancellationToken cancellationToken)
    {
        var idleSince = idleSinceUtc.ToUniversalTime();
        var versions = db.Set<AgentPromptVersion>();
        var retired = versions.Where(v => v.Role == role
            && (v.LastClaimUtc == null || v.LastClaimUtc < idleSince)
            && versions.Any(w => w.Role == role && w.PromptVersion != v.PromptVersion && w.LastClaimUtc >= idleSince));
        Expression<Func<Conversation, bool>> eligible = c => c.Status == ConversationStatus.Open && retired.Any(v => v.PromptVersion == c.PromptVersion);
        var ids = await db.Set<Conversation>().Where(eligible).OrderBy(c => c.Id).Take(maxCount).Select(c => c.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (ids.Count == 0)
        {
            return [];
        }

        await db.Set<Conversation>()
            .Where(eligible)
            .Where(c => ids.Contains(c.Id))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(c => c.Status, ConversationStatus.ReadOnly)
                    .SetProperty(c => c.CloseReason, Conversation.PromptVersionRetiredCloseReason)
                    .SetProperty(c => c.Version, c => c.Version + 1),
                cancellationToken)
            .ConfigureAwait(false);
        return await db.Set<Conversation>()
            .Where(c => ids.Contains(c.Id) && c.Status == ConversationStatus.ReadOnly && c.CloseReason == Conversation.PromptVersionRetiredCloseReason)
            .OrderBy(c => c.Id)
            .Select(c => c.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<IReadOnlyList<EndedTurn>> FailQueuedOfRetiredAsync(int maxCount, CancellationToken cancellationToken)
    {
        var readOnly = db.Set<Conversation>().Where(c => c.Status == ConversationStatus.ReadOnly).Select(c => c.Id);
        return EndAsync(
            t => t.Kind == AgentTurnKind.Chat && t.Status == AgentTurnStatus.Queued && readOnly.Contains(t.ConversationId), AgentTurnStatus.Failed, AgentErrors.PromptVersionRetired, maxCount, cancellationToken);
    }

    public Task<IReadOnlyList<EndedTurn>> FailReviewsOfRetiredAsync(DateTimeOffset nowUtc, DateTimeOffset idleSinceUtc, int maxCount, CancellationToken cancellationToken)
    {
        var now = nowUtc.ToUniversalTime();
        var idleSince = idleSinceUtc.ToUniversalTime();
        var versions = db.Set<AgentPromptVersion>();
        return EndAsync(
            t => t.Kind == AgentTurnKind.Review
                && (t.Status == AgentTurnStatus.Queued || (t.Status == AgentTurnStatus.Running && t.LeaseExpiresAtUtc <= now))
                && versions.Any(v => v.PromptVersion == t.PromptVersion && v.Role == t.ReviewerRole && (v.LastClaimUtc == null || v.LastClaimUtc < idleSince)
                    && versions.Any(w => w.Role == v.Role && w.PromptVersion != v.PromptVersion && w.LastClaimUtc >= idleSince)),
            AgentTurnStatus.Failed,
            AgentErrors.PromptVersionRetired,
            maxCount,
            cancellationToken);
    }

    public Task<IReadOnlyList<EndedTurn>> InterruptExpiredReviewsAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken cancellationToken) =>
        EndAsync(ExpiredReview(nowUtc.ToUniversalTime()), AgentTurnStatus.Interrupted, AgentErrors.TurnInterrupted, maxCount, cancellationToken);

    public Task<bool> AnyExpiredReviewAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        db.Set<AgentTurn>().AnyAsync(ExpiredReview(nowUtc.ToUniversalTime()), cancellationToken);

    private static Expression<Func<AgentTurn, bool>> ExpiredReview(DateTimeOffset now) =>
        t => t.Kind == AgentTurnKind.Review && t.DeadlineUtc <= now && (t.Status == AgentTurnStatus.Queued || (t.Status == AgentTurnStatus.Running && t.LeaseExpiresAtUtc <= now));

    public Task<IReadOnlyList<EndedTurn>> CancelStoppedAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken cancellationToken)
    {
        var now = nowUtc.ToUniversalTime();
        return EndAsync(
            t => t.CancelRequested && (t.Status == AgentTurnStatus.Queued || (t.Status == AgentTurnStatus.Running && t.LeaseExpiresAtUtc <= now)),
            AgentTurnStatus.Cancelled,
            errorCode: null,
            maxCount,
            cancellationToken);
    }

    public Task<IReadOnlyList<EndedTurn>> InterruptExpiredAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken cancellationToken)
    {
        var now = nowUtc.ToUniversalTime();
        return EndAsync(
            t => t.DeadlineUtc <= now && (t.Status == AgentTurnStatus.Queued || (t.Status == AgentTurnStatus.Running && t.LeaseExpiresAtUtc <= now)),
            AgentTurnStatus.Interrupted,
            AgentErrors.TurnInterrupted,
            maxCount,
            cancellationToken);
    }

    public Task<IReadOnlyList<EndedTurn>> AbandonExpiredAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken cancellationToken)
    {
        var now = nowUtc.ToUniversalTime();
        return EndAsync(
            t => t.Status == AgentTurnStatus.Running && t.LeaseExpiresAtUtc <= now && t.DeadlineUtc > now && t.Attempt >= AgentTurn.MaxAttempts,
            AgentTurnStatus.Failed,
            AgentErrors.TurnAbandoned,
            maxCount,
            cancellationToken);
    }

    public async Task<bool> TryTakeAsync(Guid claimKey, string promptVersion, DateTimeOffset nowUtc, DateTimeOffset leaseExpiresAtUtc, CancellationToken cancellationToken)
    {
        var now = nowUtc.ToUniversalTime();
        var expires = leaseExpiresAtUtc.ToUniversalTime();
        var conversations = db.Set<Conversation>();
        Expression<Func<AgentTurn, bool>> claimable = t => t.Kind == AgentTurnKind.Chat
            && !t.CancelRequested
            && (t.Status == AgentTurnStatus.Queued || (t.Status == AgentTurnStatus.Running && t.LeaseExpiresAtUtc <= now))
            && t.DeadlineUtc > now
            && t.Attempt < AgentTurn.MaxAttempts
            && conversations.Any(c => c.Id == t.ConversationId && c.Status == ConversationStatus.Open && (c.PromptVersion == null || c.PromptVersion == promptVersion));
        var candidates = await db.Set<AgentTurn>()
            .Where(claimable)
            .OrderBy(t => t.Id)
            .Take(TakeCandidates)
            .Select(t => new { t.Id, t.ConversationId })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var candidate in candidates)
        {
            // Another claim may have taken it since the read: the WHERE is checked again on the locked row.
            var taken = await db.Set<AgentTurn>()
                .Where(claimable)
                .Where(t => t.Id == candidate.Id)
                .ExecuteUpdateAsync(
                    set => set
                        .SetProperty(t => t.Status, AgentTurnStatus.Running)
                        .SetProperty(t => t.LeaseOwner, claimKey)
                        .SetProperty(t => t.LeaseExpiresAtUtc, expires)
                        .SetProperty(t => t.Attempt, t => (byte)(t.Attempt + 1))
                        .SetProperty(t => t.Version, t => t.Version + 1),
                    cancellationToken)
                .ConfigureAwait(false);
            if (taken == 1)
            {
                await conversations
                    .Where(c => c.Id == candidate.ConversationId && c.PromptVersion == null)
                    .ExecuteUpdateAsync(
                        set => set
                            .SetProperty(c => c.PromptVersion, promptVersion)
                            .SetProperty(c => c.Version, c => c.Version + 1),
                        cancellationToken)
                    .ConfigureAwait(false);
                return true;
            }
        }

        return false;
    }

    public async Task<bool> TryTakeReviewAsync(Guid claimKey, IReadOnlyList<ReviewerOffer> offers, DateTimeOffset nowUtc, DateTimeOffset leaseExpiresAtUtc, CancellationToken cancellationToken)
    {
        var now = nowUtc.ToUniversalTime();
        var expires = leaseExpiresAtUtc.ToUniversalTime();
        var roles = offers.Select(o => o.ReviewerRole).ToList();
        var stamped = offers.Select(o => o.ReviewerRole + "|" + o.PromptVersion).ToList();
        Expression<Func<AgentTurn, bool>> claimable = t => t.Kind == AgentTurnKind.Review
            && !t.CancelRequested
            && (t.Status == AgentTurnStatus.Queued || (t.Status == AgentTurnStatus.Running && t.LeaseExpiresAtUtc <= now))
            && t.DeadlineUtc > now
            && t.Attempt < AgentTurn.MaxAttempts
            && roles.Contains(t.ReviewerRole!)
            && (t.PromptVersion == null || stamped.Contains(t.ReviewerRole + "|" + t.PromptVersion));
        var candidates = await db.Set<AgentTurn>()
            .Where(claimable)
            .OrderBy(t => t.Id)
            .Take(TakeCandidates)
            .Select(t => new { t.Id, t.ReviewerRole })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var candidate in candidates)
        {
            // The first claim stamps the version, so a resumed step runs under the prompt it started with (docs/23 §4.4).
            var version = offers.First(o => o.ReviewerRole == candidate.ReviewerRole).PromptVersion;
            var taken = await db.Set<AgentTurn>()
                .Where(claimable)
                .Where(t => t.Id == candidate.Id)
                .ExecuteUpdateAsync(
                    set => set
                        .SetProperty(t => t.Status, AgentTurnStatus.Running)
                        .SetProperty(t => t.LeaseOwner, claimKey)
                        .SetProperty(t => t.LeaseExpiresAtUtc, expires)
                        .SetProperty(t => t.PromptVersion, version)
                        .SetProperty(t => t.Attempt, t => (byte)(t.Attempt + 1))
                        .SetProperty(t => t.Version, t => t.Version + 1),
                    cancellationToken)
                .ConfigureAwait(false);
            if (taken == 1)
            {
                return true;
            }
        }

        return false;
    }

    public async Task<IReadOnlyList<TResult>> ListNewestContextAsync<TResult>(
        int conversationId, int maxCount, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        var newestFirst = await db.Set<ConversationMessage>()
            .AsNoTracking()
            .Where(m => m.ConversationId == conversationId && m.InContext)
            .OrderByDescending(m => m.Sequence).ThenByDescending(m => m.Id)
            .Take(Math.Clamp(maxCount, 1, ConversationMessage.ReadMaxCount + 1))
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        newestFirst.Reverse();
        return newestFirst;
    }

    public async Task<bool> RenewLeaseAsync(int turnId, Guid leaseOwner, DateTimeOffset nowUtc, DateTimeOffset leaseExpiresAtUtc, CancellationToken cancellationToken)
    {
        var now = nowUtc.ToUniversalTime();
        var expires = leaseExpiresAtUtc.ToUniversalTime();
        return await db.Set<AgentTurn>()
            .Where(t => t.Id == turnId && t.Status == AgentTurnStatus.Running && t.LeaseOwner == leaseOwner && t.LeaseExpiresAtUtc > now)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(t => t.LeaseExpiresAtUtc, expires)
                    .SetProperty(t => t.Version, t => t.Version + 1),
                cancellationToken)
            .ConfigureAwait(false) == 1;
    }

    public async Task<bool> RenewForModelCallAsync(
        int turnId, Guid leaseOwner, DateTimeOffset nowUtc, DateTimeOffset leaseExpiresAtUtc, int sequence, int maxModelCalls, CancellationToken cancellationToken)
    {
        var now = nowUtc.ToUniversalTime();
        var expires = leaseExpiresAtUtc.ToUniversalTime();
        return await db.Set<AgentTurn>()
            .Where(t => t.Id == turnId && t.Status == AgentTurnStatus.Running && t.LeaseOwner == leaseOwner && t.LeaseExpiresAtUtc > now && t.DeadlineUtc > now
                && (sequence <= t.ModelCalls || sequence <= maxModelCalls))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(t => t.LeaseExpiresAtUtc, expires)
                    .SetProperty(t => t.ModelCalls, t => t.ModelCalls < sequence ? sequence : t.ModelCalls)
                    .SetProperty(t => t.Version, t => t.Version + 1),
                cancellationToken)
            .ConfigureAwait(false) == 1;
    }

    public async Task<bool> FenceAsync(int turnId, Guid leaseOwner, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        var now = nowUtc.ToUniversalTime();
        return await db.Set<AgentTurn>()
            .Where(t => t.Id == turnId && t.Status == AgentTurnStatus.Running && t.LeaseOwner == leaseOwner && t.LeaseExpiresAtUtc > now)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.Version, t => t.Version + 1), cancellationToken)
            .ConfigureAwait(false) == 1;
    }

    public async Task<bool> CountToolCallAsync(int turnId, Guid leaseOwner, DateTimeOffset nowUtc, int maxToolCalls, CancellationToken cancellationToken)
    {
        var now = nowUtc.ToUniversalTime();
        return await db.Set<AgentTurn>()
            .Where(t => t.Id == turnId && t.Status == AgentTurnStatus.Running && t.LeaseOwner == leaseOwner && t.LeaseExpiresAtUtc > now && t.ToolCalls < maxToolCalls)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.ToolCalls, t => t.ToolCalls + 1).SetProperty(t => t.Version, t => t.Version + 1), cancellationToken)
            .ConfigureAwait(false) == 1;
    }

    public Task<TResult?> FindModelCallAsync<TResult>(int turnId, int sequence, byte attempt, Expression<Func<AgentModelCall, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return db.Set<AgentModelCall>().AsNoTracking().Where(c => c.TurnId == turnId && c.Sequence == sequence && c.Attempt == attempt).Select(selector).FirstOrDefaultAsync(cancellationToken);
    }

    public void AddModelCall(AgentModelCall modelCall) => db.Set<AgentModelCall>().Add(modelCall);

    public async Task<IReadOnlyList<TResult>> ListContextAfterAsync<TResult>(
        int conversationId, int afterSequence, int maxCount, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await db.Set<ConversationMessage>()
            .AsNoTracking()
            .Where(m => m.ConversationId == conversationId && m.InContext && m.Sequence > afterSequence)
            .OrderBy(m => m.Sequence).ThenBy(m => m.Id)
            .Take(Math.Clamp(maxCount, 1, ConversationMessage.ReadMaxCount + 1))
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<int> LastSequenceAsync(int conversationId, CancellationToken cancellationToken) =>
        await db.Set<ConversationMessage>().Where(m => m.ConversationId == conversationId).MaxAsync(m => (int?)m.Sequence, cancellationToken).ConfigureAwait(false) ?? 0;

    public Task<TResult?> FindMessageAsync<TResult>(Guid creationKey, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return db.Set<ConversationMessage>().AsNoTracking().Where(m => m.CreationKey == creationKey).Select(selector).FirstOrDefaultAsync(cancellationToken);
    }

    public Task<TResult?> GetAsync<TResult>(int turnId, Expression<Func<AgentTurn, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return db.Set<AgentTurn>().AsNoTracking().Where(t => t.Id == turnId).Select(selector).FirstOrDefaultAsync(cancellationToken);
    }

    public Task<AgentTurn?> GetForUpdateAsync(int turnId, CancellationToken cancellationToken) =>
        db.Set<AgentTurn>().AsTracking().FirstOrDefaultAsync(t => t.Id == turnId, cancellationToken);

    public Task<bool> HasUntrustedToolResultAsync(int turnId, CancellationToken cancellationToken)
    {
        var starts = db.Set<AgentToolCallStart>().Where(s => s.TurnId == turnId);
        return db.Set<AgentToolCallResult>()
            .AnyAsync(
                r => starts.Any(s => s.ConversationId == r.ConversationId && s.ToolUseId == r.ToolUseId) && r.ResultJson.Contains(UntrustedProperty),
                cancellationToken);
    }


    private async Task<IReadOnlyList<EndedTurn>> EndAsync(Expression<Func<AgentTurn, bool>> condition, AgentTurnStatus status, string? errorCode, int maxCount, CancellationToken cancellationToken)
    {
        var ids = await db.Set<AgentTurn>().Where(condition).OrderBy(t => t.Id).Take(maxCount).Select(t => t.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (ids.Count == 0)
        {
            return [];
        }

        await db.Set<AgentTurn>()
            .Where(condition)
            .Where(t => ids.Contains(t.Id))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(t => t.Status, status)
                    .SetProperty(t => t.ErrorCode, errorCode)
                    .SetProperty(t => t.Version, t => t.Version + 1),
                cancellationToken)
            .ConfigureAwait(false);
        return await db.Set<AgentTurn>()
            .Where(t => ids.Contains(t.Id) && t.Status == status && t.ErrorCode == errorCode)
            .OrderBy(t => t.Id)
            .Select(t => new EndedTurn(
                t.Id,
                t.ConversationId,
                t.Kind == AgentTurnKind.Review
                    ? new EndedReviewTurn(t.ChainId!.Value, t.Step!.Value, t.PromptVersion, t.Status, t.ErrorCode, t.SenderRoles, t.SenderSessionIssuedAtUtc)
                    : null))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
