using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Reviews;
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

    public async Task<TResult?> GetChainAsync<TResult>(int chainId, Expression<Func<ReviewChain, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await db.Set<ReviewChain>().AsNoTracking().Where(c => c.Id == chainId).Select(selector).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<ReviewChain?> FindChainByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) =>
        db.Set<ReviewChain>().AsNoTracking().FirstOrDefaultAsync(c => c.CreationKey == creationKey, cancellationToken);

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
