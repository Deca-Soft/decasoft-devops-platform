using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Decasoft.DevOpsPlatform.WebTests;

/// <summary>
/// Platform runs (DOP-170) for a host without a database, kept as added; the unique creation key and the one open run per request
/// the SQL schema holds are checked on add.
/// </summary>
internal sealed class InMemoryPlatformRuns : IPlatformRunRepository
{
    private readonly Lock _lock = new();
    private readonly List<PlatformRun> _runs = [];

    public IReadOnlyList<PlatformRun> Runs
    {
        get
        {
            lock (_lock)
            {
                return [.. _runs];
            }
        }
    }

    public void ReplaceRepository(IServiceCollection services)
    {
        services.RemoveAll<IPlatformRunRepository>();
        services.AddSingleton<IPlatformRunRepository>(this);
    }

    public void Add(PlatformRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        lock (_lock)
        {
            if (_runs.Any(r => r.CreationKey == run.CreationKey))
            {
                throw new DomainException(PersistenceErrorCodes.DuplicateKey, DomainErrorKind.Conflict, "The row already exists.");
            }

            if (_runs.Any(r => r.ChangeRequestId == run.ChangeRequestId && IsOpen(r)))
            {
                throw new DomainException(PlatformRunCodes.OpenExists, DomainErrorKind.Conflict, "The request already has a platform run queued or deploying.");
            }

            typeof(PlatformRun).GetProperty(nameof(PlatformRun.Id))!.SetValue(run, _runs.Count + 1);
            _runs.Add(run);
        }
    }

    public Task<PlatformRun?> GetForUpdateAsync(int platformRunId, CancellationToken cancellationToken) => Locked(() => _runs.FirstOrDefault(r => r.Id == platformRunId));

    public Task<PlatformRun?> GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken) => Locked(() => _runs.FirstOrDefault(r => r.ClaimKey == claimKey));

    public Task<PlatformRun?> GetNextToTakeForUpdateAsync(IReadOnlyCollection<int> skippedIds, CancellationToken cancellationToken) =>
        Locked(() => _runs.Where(r => r.Status == PlatformRunStatus.Queued || (r.Status == PlatformRunStatus.Running && !skippedIds.Contains(r.Id))).OrderBy(r => r.Id).FirstOrDefault());

    public Task<bool> AnyOpenForRequestAsync(int changeRequestId, DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        Locked(() => _runs.Any(r => r.ChangeRequestId == changeRequestId && IsOpen(r) && r.ExpiresAtUtc > nowUtc));

    public Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) =>
        Locked(() => _runs.Where(IsOpen).Select(r => (DateTimeOffset?)r.ExpiresAtUtc).Min());

    public Task<TResult?> GetLatestForRequestAsync<TResult>(int changeRequestId, Expression<Func<PlatformRun, TResult>> selector, CancellationToken cancellationToken) =>
        Locked(() => _runs.Where(r => r.ChangeRequestId == changeRequestId).OrderByDescending(r => r.Id).AsQueryable().Select(selector).FirstOrDefault());

    private static bool IsOpen(PlatformRun run) => run.Status is PlatformRunStatus.Queued or PlatformRunStatus.Running;

    private Task<T> Locked<T>(Func<T> read)
    {
        lock (_lock)
        {
            return Task.FromResult(read());
        }
    }
}
