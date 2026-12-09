using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence.Conversations;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Reviews;

internal sealed class ReviewRepository(PlatformDbContext db) : IReviewRepository
{
    // A chain has 4 steps and each step at most 64 fields' findings and disputes.
    private const int MaxFindingsPerChain = 4 * 64 * 4;

    public void AddChain(ReviewChain chain) => db.Set<ReviewChain>().Add(chain);

    public void AddStepStart(ReviewStepStart start) => db.Set<ReviewStepStart>().Add(start);

    public void AddOutcome(ReviewStepOutcomeRecord outcome) => db.Set<ReviewStepOutcomeRecord>().Add(outcome);

    public void AddFinding(ReviewFinding finding) => db.Set<ReviewFinding>().Add(finding);

    public void AddAnswer(ReviewFindingAnswer answer) => db.Set<ReviewFindingAnswer>().Add(answer);

    public void AddInformationalAck(ReviewInformationalAck acknowledgement) => db.Set<ReviewInformationalAck>().Add(acknowledgement);

    public async Task<IReadOnlyList<RecordedAnswer>> ListAnswersAsync(int changeRequestId, ReviewSide side, CancellationToken cancellationToken) =>
        await (from a in db.Set<ReviewFindingAnswer>().AsNoTracking()
               join f in db.Set<ReviewFinding>() on a.FindingId equals f.Id
               join c in db.Set<ReviewChain>() on f.ChainId equals c.Id
               where c.ChangeRequestId == changeRequestId && c.Side == side
               orderby a.Id descending
               select new RecordedAnswer(
                   a.Id, a.UserId, a.Kind, a.Reason, a.CarriedFromAnswerId,
                   new ChainFinding(f.Id, f.Step, f.Code, f.Tier, f.Field, f.SubjectSha256, f.DuplicateOfFindingId, f.DisputesFindingId),
                   c.Id, c.RequestVersion))
            .Take(IReviewRepository.MaxAnswersPerRequest)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public Task<bool> IsAcknowledgedAsync(int chainId, CancellationToken cancellationToken) =>
        db.Set<ReviewInformationalAck>().AsNoTracking().AnyAsync(a => a.ChainId == chainId, cancellationToken);

    public async Task<TResult?> GetChainAsync<TResult>(int chainId, Expression<Func<ReviewChain, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await db.Set<ReviewChain>().AsNoTracking().Where(c => c.Id == chainId).Select(selector).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<ReviewChain?> FindChainByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) =>
        db.Set<ReviewChain>().AsNoTracking().FirstOrDefaultAsync(c => c.CreationKey == creationKey, cancellationToken);

    public async Task<IReadOnlyList<ChainState>> ListChainsAsync(int changeRequestId, ReviewSide side, CancellationToken cancellationToken)
    {
        var outcomes = db.Set<ReviewStepOutcomeRecord>();
        var rows = await db.Set<ReviewChain>()
            .AsNoTracking()
            .Where(c => c.ChangeRequestId == changeRequestId && c.Side == side)
            .OrderBy(c => c.Id)
            .Take(IReviewRepository.MaxChainsPerRequest)
            .Select(c => new
            {
                c.Id,
                c.CreationKey,
                c.RequestVersion,
                c.Run,
                c.StartedByUserId,
                Outcomes = outcomes.Where(o => o.ChainId == c.Id).OrderBy(o => o.Step).Select(o => new StepEnd(o.Step, o.Outcome, o.ReasonCode)).ToList(),
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return [.. rows.Select(c => new ChainState(c.Id, c.CreationKey, c.RequestVersion, c.Run, c.StartedByUserId, c.Outcomes))];
    }

    public async Task<IReadOnlyList<IReadOnlyList<StepEnd>>> ListRequesterOutcomesOfConversationAsync(int conversationId, CancellationToken cancellationToken)
    {
        var outcomes = db.Set<ReviewStepOutcomeRecord>();
        var turns = db.Set<AgentTurn>();
        var rows = await db.Set<ReviewChain>()
            .AsNoTracking()
            .Where(c => c.Side == ReviewSide.Requester && turns.Any(t => t.ChainId == c.Id && t.ConversationId == conversationId))
            .OrderBy(c => c.Id)
            .Take(IReviewRepository.MaxChainsPerRequest)
            .Select(c => outcomes.Where(o => o.ChainId == c.Id).OrderBy(o => o.Step).Select(o => new StepEnd(o.Step, o.Outcome, o.ReasonCode)).ToList())
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return [.. rows];
    }

    public Task<int?> FindReviewRequesterAsync(int turnId, CancellationToken cancellationToken) =>
        db.Set<AgentTurn>()
            .AsNoTracking()
            .Where(t => t.Id == turnId)
            .Join(db.Set<ReviewChain>(), t => t.ChainId, c => (int?)c.Id, (t, c) => c.ChangeRequestId)
            .Join(db.Set<ChangeRequest>(), id => id, r => r.Id, (id, r) => (int?)r.RequesterUserId)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<IReadOnlyList<EndedTurn>> InterruptExpiredReviewsAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken cancellationToken) =>
        AgentTurnRepository.EndAsync(db, ExpiredReview(nowUtc.ToUniversalTime()), AgentTurnStatus.Interrupted, AgentErrors.TurnInterrupted, maxCount, cancellationToken);

    public Task<bool> AnyExpiredReviewAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        db.Set<AgentTurn>().AnyAsync(ExpiredReview(nowUtc.ToUniversalTime()), cancellationToken);

    private static Expression<Func<AgentTurn, bool>> ExpiredReview(DateTimeOffset now) =>
        t => t.Kind == AgentTurnKind.Review && t.DeadlineUtc <= now && (t.Status == AgentTurnStatus.Queued || (t.Status == AgentTurnStatus.Running && t.LeaseExpiresAtUtc <= now));

    // Both statements lock the user's row for the day: two starts at once count one after the other, never past the cap.
    public async Task<bool> TryCountChainStartAsync(int userId, DateOnly day, int max, CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO [ReviewChainStarts] ([UserId], [Day], [Count])
            SELECT {userId}, {day}, 0
            WHERE NOT EXISTS (SELECT 1 FROM [ReviewChainStarts] WITH (UPDLOCK, HOLDLOCK) WHERE [UserId] = {userId} AND [Day] = {day});
            """,
            cancellationToken).ConfigureAwait(false);
        return await db.Set<ReviewChainStart>()
            .Where(s => s.UserId == userId && s.Day == day && s.Count < max)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.Count, s => s.Count + 1), cancellationToken)
            .ConfigureAwait(false) == 1;
    }

    // Tracked rows count too: an outcome added earlier in the same transaction has not been saved yet.
    public async Task<IReadOnlyList<StepEnd>> ListOutcomesAsync(int chainId, CancellationToken cancellationToken)
    {
        var stored = await db.Set<ReviewStepOutcomeRecord>()
            .AsNoTracking()
            .Where(o => o.ChainId == chainId)
            .OrderBy(o => o.Step)
            .Take(ReviewChainRules.LastStep + 1)
            .Select(o => new StepEnd(o.Step, o.Outcome, o.ReasonCode))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var added = db.ChangeTracker.Entries<ReviewStepOutcomeRecord>()
            .Where(e => e.State == EntityState.Added && e.Entity.ChainId == chainId)
            .Select(e => new StepEnd(e.Entity.Step, e.Entity.Outcome, e.Entity.ReasonCode));
        return [.. stored.Concat(added).OrderBy(o => o.Step)];
    }

    public async Task<IReadOnlyList<ChainFinding>> ListFindingsAsync(int chainId, CancellationToken cancellationToken) =>
        await db.Set<ReviewFinding>()
            .AsNoTracking()
            .Where(f => f.ChainId == chainId)
            .OrderBy(f => f.Step).ThenBy(f => f.Id)
            .Take(MaxFindingsPerChain)
            .Select(f => new ChainFinding(f.Id, f.Step, f.Code, f.Tier, f.Field, f.SubjectSha256, f.DuplicateOfFindingId, f.DisputesFindingId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public async Task<IReadOnlyDictionary<int, string>> ListEvidenceAsync(int chainId, CancellationToken cancellationToken) =>
        await db.Set<ReviewFinding>()
            .AsNoTracking()
            .Where(f => f.ChainId == chainId)
            .OrderBy(f => f.Id)
            .Take(MaxFindingsPerChain)
            .Select(f => new { f.Id, f.EvidenceRefsJson })
            .ToDictionaryAsync(f => f.Id, f => f.EvidenceRefsJson, cancellationToken)
            .ConfigureAwait(false);
}
