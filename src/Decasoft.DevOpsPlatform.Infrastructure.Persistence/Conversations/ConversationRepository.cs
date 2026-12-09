using System.Data;
using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Conversations;

internal sealed class ConversationRepository(PlatformDbContext db) : IConversationRepository
{
    public const string RetentionProcedure = "dbo.DeleteExpiredConversation";

    public void Add(Conversation conversation) => db.Set<Conversation>().Add(conversation);

    public void AddMessage(ConversationMessage message) => db.Set<ConversationMessage>().Add(message);

    public void AddTurn(AgentTurn turn) => db.Set<AgentTurn>().Add(turn);

    public Task<Conversation?> GetForUpdateAsync(int conversationId, CancellationToken cancellationToken) =>
        db.Set<Conversation>().AsTracking().FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken);

    public Task<ConversationForSend?> GetOwnedForSendAsync(Guid publicId, int ownerUserId, CancellationToken cancellationToken)
    {
        var messages = db.Set<ConversationMessage>();
        var turns = db.Set<AgentTurn>();
        return db.Set<Conversation>()
            .AsTracking()
            .Where(c => c.PublicId == publicId && c.OwnerUserId == ownerUserId)
            .Select(c => new ConversationForSend(
                c,
                messages.Count(m => m.ConversationId == c.Id && m.Origin == MessageOrigin.UserTyped),
                messages.Where(m => m.ConversationId == c.Id).Max(m => (int?)m.Sequence) ?? 0,
                turns.Any(t => t.ConversationId == c.Id && (t.Status == AgentTurnStatus.Queued || t.Status == AgentTurnStatus.Running)),
                turns.Any(t => t.ConversationId == c.Id && t.Kind == AgentTurnKind.Review && (t.Status == AgentTurnStatus.Queued || t.Status == AgentTurnStatus.Running))))
            .FirstOrDefaultAsync(cancellationToken);
    }

    public Task<SendKeyUse?> FindSendAsync(Guid messageKey, Guid turnKey, CancellationToken cancellationToken)
    {
        var turns = db.Set<AgentTurn>();
        return db.Set<ConversationMessage>()
            .AsNoTracking()
            .Where(m => m.CreationKey == messageKey)
            .Join(db.Set<Conversation>(), m => m.ConversationId, c => c.Id, (m, c) => new SendKeyUse(
                c.PublicId,
                c.OwnerUserId,
                m.Origin,
                turns.Where(t => t.CreationKey == turnKey && t.ConversationId == c.Id).Select(t => (int?)t.Id).FirstOrDefault()))
            .FirstOrDefaultAsync(cancellationToken);
    }

    public Task<bool> HasActiveTurnAsync(Guid publicId, CancellationToken cancellationToken)
    {
        var conversation = db.Set<Conversation>().Where(c => c.PublicId == publicId).Select(c => c.Id);
        return db.Set<AgentTurn>()
            .AnyAsync(t => conversation.Contains(t.ConversationId) && (t.Status == AgentTurnStatus.Queued || t.Status == AgentTurnStatus.Running), cancellationToken);
    }

    public async Task<TResult?> GetLatestTurnAsync<TResult>(int conversationId, Expression<Func<AgentTurn, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await db.Set<AgentTurn>()
            .AsNoTracking()
            .Where(t => t.ConversationId == conversationId)
            .OrderByDescending(t => t.Id)
            .Select(selector)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<bool> IsPromptVersionRetiredAsync(string promptVersion, DateTimeOffset idleSinceUtc, CancellationToken cancellationToken)
    {
        var idleSince = idleSinceUtc.ToUniversalTime();
        var versions = db.Set<AgentPromptVersion>();
        return versions.AnyAsync(
            v => v.PromptVersion == promptVersion
                && (v.LastClaimUtc == null || v.LastClaimUtc < idleSince)
                && versions.Any(w => w.Role == v.Role && w.PromptVersion != v.PromptVersion && w.LastClaimUtc >= idleSince),
            cancellationToken);
    }

    public async Task<int> RequestStopAsync(int turnId, int conversationId, CancellationToken cancellationToken) =>
        await db.Set<AgentTurn>()
            .Where(t => t.Id == turnId && t.ConversationId == conversationId && t.Kind == AgentTurnKind.Chat && !t.CancelRequested
                && (t.Status == AgentTurnStatus.Queued || t.Status == AgentTurnStatus.Running))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(t => t.CancelRequested, true)
                    .SetProperty(t => t.Status, t => t.Status == AgentTurnStatus.Queued ? AgentTurnStatus.Cancelled : t.Status)
                    .SetProperty(t => t.Version, t => t.Version + 1),
                cancellationToken)
            .ConfigureAwait(false);

    public async Task<TResult?> GetOwnedAsync<TResult>(Guid publicId, int ownerUserId, Expression<Func<Conversation, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await db.Set<Conversation>()
            .AsNoTracking()
            .Where(c => c.PublicId == publicId && c.OwnerUserId == ownerUserId)
            .Select(selector)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<TResult?> GetOwnedByIdAsync<TResult>(int conversationId, int ownerUserId, Expression<Func<Conversation, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await db.Set<Conversation>()
            .AsNoTracking()
            .Where(c => c.Id == conversationId && c.OwnerUserId == ownerUserId)
            .Select(selector)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<Guid?> FindOpenForRequestAsync(int ownerUserId, int changeRequestId, CancellationToken cancellationToken) =>
        await db.Set<Conversation>()
            .AsNoTracking()
            .Where(c => c.OwnerUserId == ownerUserId && c.DraftChangeRequestId == changeRequestId && c.Status == ConversationStatus.Open)
            .OrderByDescending(c => c.Id)
            .Select(c => (Guid?)c.PublicId)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

    public async Task<IReadOnlyList<TResult>> ListBoundToRequestAsync<TResult>(int changeRequestId, Expression<Func<Conversation, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await db.Set<Conversation>()
            .AsNoTracking()
            .Where(c => c.DraftChangeRequestId == changeRequestId)
            .OrderByDescending(c => c.Id)
            .Take(Conversation.BoundToRequestMaxCount)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<MessageLength>> ListOwnedMessageLengthsAsync(int conversationId, int ownerUserId, int afterSequence, int maxCount, CancellationToken cancellationToken) =>
        await OwnedMessages(conversationId, ownerUserId, afterSequence, int.MaxValue, maxCount)
            .Select(m => new MessageLength(m.Sequence, (EF.Functions.DataLength(m.ContentJson) ?? 0) / sizeof(char)))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public async Task<IReadOnlyList<TResult>> ListOwnedMessagesAsync<TResult>(
        int conversationId, int ownerUserId, int afterSequence, int throughSequence, int maxCount, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await OwnedMessages(conversationId, ownerUserId, afterSequence, throughSequence, maxCount)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<int>> ListRetentionCandidatesAsync(int afterConversationId, DateTimeOffset lastActivityBeforeUtc, int maxCount, CancellationToken cancellationToken)
    {
        var take = Math.Clamp(maxCount, 1, Conversation.RetentionListMaxCount);
        var before = lastActivityBeforeUtc.ToUniversalTime();
        var turns = db.Set<AgentTurn>();
        var submitted = db.Set<AuditEntry>().Where(a => a.Action == AuditEntry.ChangeRequestSubmitted);
        return await db.Set<Conversation>()
            .AsNoTracking()
            .Where(c => c.Id > afterConversationId
                && c.LastActivityUtc < before
                && !turns.Any(t => t.ConversationId == c.Id && (t.Status == AgentTurnStatus.Queued || t.Status == AgentTurnStatus.Running))
                && (c.DraftChangeRequestId == null || !submitted.Any(a => a.ChangeRequestId == c.DraftChangeRequestId)))
            .OrderBy(c => c.Id)
            .Take(take)
            .Select(c => c.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    // Raw SQL runs outside the execution strategy unless put inside it. Inside, a procedure whose answer was lost runs again,
    // finds the conversation gone and reports 0, as a retried bulk statement does.
    public Task<int> DeleteExpiredAsync(int conversationId, int retentionDays, DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(
            (conversationId, retentionDays, nowUtc: nowUtc.ToUniversalTime()),
            async (_, state, ct) =>
            {
                var deleted = new SqlParameter("@Deleted", SqlDbType.Int) { Direction = ParameterDirection.Output };
                await db.Database.ExecuteSqlRawAsync(
                    $"EXEC {RetentionProcedure} @ConversationId = @ConversationId, @RetentionDays = @RetentionDays, @NowUtc = @NowUtc, @Deleted = @Deleted OUTPUT;",
                    [
                        new SqlParameter("@ConversationId", SqlDbType.Int) { Value = state.conversationId },
                        new SqlParameter("@RetentionDays", SqlDbType.Int) { Value = state.retentionDays },
                        new SqlParameter("@NowUtc", SqlDbType.DateTimeOffset) { Value = state.nowUtc },
                        deleted,
                    ],
                    ct).ConfigureAwait(false);
                return (int)deleted.Value;
            },
            verifySucceeded: null,
            cancellationToken);

    private IQueryable<ConversationMessage> OwnedMessages(int conversationId, int ownerUserId, int afterSequence, int throughSequence, int maxCount)
    {
        var take = Math.Clamp(maxCount, 1, ConversationMessage.ReadMaxCount + 1);
        var owned = db.Set<Conversation>().Where(c => c.Id == conversationId && c.OwnerUserId == ownerUserId);
        return db.Set<ConversationMessage>()
            .AsNoTracking()
            .Where(m => m.ConversationId == conversationId && m.Sequence > afterSequence && m.Sequence <= throughSequence && owned.Any())
            .OrderBy(m => m.Sequence).ThenBy(m => m.Id)
            .Take(take);
    }
}
