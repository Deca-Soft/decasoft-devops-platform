using System.Linq.Expressions;

namespace Decasoft.DevOpsPlatform.Domain.Requests;

public interface IPlatformRunRepository
{
    void Add(PlatformRun run);

    Task<PlatformRun?> GetForUpdateAsync(int platformRunId, CancellationToken cancellationToken);

    Task<PlatformRun?> GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken);

    /// <summary>The oldest run whose row says queued, or running and not in <paramref name="skippedIds"/>, expired or not.</summary>
    Task<PlatformRun?> GetNextToTakeForUpdateAsync(IReadOnlyCollection<int> skippedIds, CancellationToken cancellationToken);

    /// <summary>
    /// Whether the request has a run whose row says queued or running and that has not expired at <paramref name="nowUtc"/>: open as
    /// a reader sees it (<see cref="PlatformRun.IsOpenAt"/>).
    /// </summary>
    Task<bool> AnyOpenForRequestAsync(int changeRequestId, DateTimeOffset nowUtc, CancellationToken cancellationToken);

    /// <summary>The earliest expiry of the runs whose row still says queued or running; null when there is none.</summary>
    Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken);

    /// <summary>The request's newest platform run.</summary>
    Task<TResult?> GetLatestForRequestAsync<TResult>(int changeRequestId, Expression<Func<PlatformRun, TResult>> selector, CancellationToken cancellationToken);
}
