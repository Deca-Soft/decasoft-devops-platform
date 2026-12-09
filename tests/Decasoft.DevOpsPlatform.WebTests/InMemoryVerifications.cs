using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Decasoft.DevOpsPlatform.WebTests;

/// <summary>
/// Verifications after a run for a host without a database, kept as added; the unique creation key and the one open verification per
/// request the SQL schema holds are checked on add.
/// </summary>
internal sealed class InMemoryVerifications : IRunVerificationRepository
{
    private readonly Lock _lock = new();
    private readonly List<RunVerification> _verifications = [];

    public IReadOnlyList<RunVerification> Verifications
    {
        get
        {
            lock (_lock)
            {
                return [.. _verifications];
            }
        }
    }

    public void ReplaceRepository(IServiceCollection services)
    {
        services.RemoveAll<IRunVerificationRepository>();
        services.AddSingleton<IRunVerificationRepository>(this);
    }

    public void Add(RunVerification verification)
    {
        ArgumentNullException.ThrowIfNull(verification);
        lock (_lock)
        {
            if (_verifications.Any(v => v.CreationKey == verification.CreationKey))
            {
                throw new DomainException(PersistenceErrorCodes.DuplicateKey, DomainErrorKind.Conflict, "The row already exists.");
            }

            if (_verifications.Any(v => v.ChangeRequestId == verification.ChangeRequestId && IsOpen(v)))
            {
                throw new DomainException(VerificationErrorCodes.OpenExists, DomainErrorKind.Conflict, "The request already has a verification waiting or running.");
            }

            typeof(RunVerification).GetProperty(nameof(RunVerification.Id))!.SetValue(verification, _verifications.Count + 1);
            _verifications.Add(verification);
        }
    }

    public Task<RunVerification?> GetForUpdateAsync(int runVerificationId, CancellationToken cancellationToken) => Locked(() => _verifications.FirstOrDefault(v => v.Id == runVerificationId));

    public Task<RunVerification?> GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken) => Locked(() => _verifications.FirstOrDefault(v => v.ClaimKey == claimKey));

    public Task<RunVerification?> GetOpenForRequestForUpdateAsync(int changeRequestId, CancellationToken cancellationToken) =>
        Locked(() => _verifications.FirstOrDefault(v => v.ChangeRequestId == changeRequestId && IsOpen(v)));

    public Task<RunVerification?> GetNextToTakeForUpdateAsync(DateTimeOffset nowUtc, IReadOnlyCollection<int> skippedIds, CancellationToken cancellationToken) =>
        Locked(() => _verifications
            .Where(v => (v.Status == VerificationStatus.Queued || (v.Status == VerificationStatus.Running && !skippedIds.Contains(v.Id)))
                && v.ExpiresAtUtc - nowUtc >= ExpiringRun<VerificationStatus>.MinimumTimeToStart)
            .OrderBy(v => v.Id)
            .FirstOrDefault());

    public Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) =>
        Locked(() => _verifications.Where(IsOpen).Select(v => (DateTimeOffset?)v.ExpiresAtUtc).Min());

    public Task<IReadOnlyList<RunVerification>> ListExpiredOpenForUpdateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        Locked<IReadOnlyList<RunVerification>>(() => [.. _verifications.Where(v => IsOpen(v) && v.ExpiresAtUtc <= nowUtc).OrderBy(v => v.Id).Take(RunVerification.ExpiredBatchSize)]);

    public Task<TResult?> GetLatestForRequestAsync<TResult>(int changeRequestId, Expression<Func<RunVerification, TResult>> selector, CancellationToken cancellationToken) =>
        Locked(() => _verifications.Where(v => v.ChangeRequestId == changeRequestId).OrderByDescending(v => v.Id).AsQueryable().Select(selector).FirstOrDefault());

    public Task<IReadOnlyList<TResult>> ListLatestPerRunAsync<TResult>(int changeRequestId, Expression<Func<RunVerification, TResult>> selector, CancellationToken cancellationToken) =>
        Locked<IReadOnlyList<TResult>>(() => [.. _verifications
            .Where(v => v.ChangeRequestId == changeRequestId
                && !_verifications.Any(newer => newer.ChangeRequestId == v.ChangeRequestId && newer.VersionNumber == v.VersionNumber && newer.Attempt == v.Attempt && newer.Id > v.Id))
            .OrderByDescending(v => v.VersionNumber).ThenByDescending(v => v.Attempt).Take(ChangeRequest.ListMaxCount).AsQueryable().Select(selector)]);

    private static bool IsOpen(RunVerification verification) => verification.Status is VerificationStatus.Queued or VerificationStatus.Running;

    private Task<T> Locked<T>(Func<T> read)
    {
        lock (_lock)
        {
            return Task.FromResult(read());
        }
    }
}
