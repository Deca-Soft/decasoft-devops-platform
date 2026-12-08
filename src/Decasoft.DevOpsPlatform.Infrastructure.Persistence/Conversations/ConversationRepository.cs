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
