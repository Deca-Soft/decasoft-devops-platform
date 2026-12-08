using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Jobs;

namespace Decasoft.DevOpsPlatform.Application.Jobs;

/// <summary>One run's hold on a job lease. Each run is a new owner, so a lease left by an earlier run is never mistaken for this one's.</summary>
internal sealed class JobRunLease(IBackgroundOperationRunner runner, TimeProvider time, JobLeaseTiming timing, string leaseName)
{
    public const string TakenOver = "TakenOver";

    private readonly Guid _ownerId = Guid.NewGuid();
    private DateTimeOffset _confirmedAt;

    /// <summary>Why the lease was lost: "TakenOver", or the type of the error that stopped the renewal.</summary>
    public string? LostCause { get; private set; }

    public async Task<JobLeaseAttempt> TryAcquireAsync(CancellationToken cancellationToken)
    {
        var askedAt = time.GetUtcNow();
        var attempt = await runner.RunAsync<JobLeases, JobLeaseAttempt>(
            (leases, ct) => leases.TryAcquireAsync(leaseName, _ownerId, timing.Duration, ct), cancellationToken).ConfigureAwait(false);
        _confirmedAt = askedAt;
        return attempt;
    }

    /// <summary>
    /// Throws <see cref="JobLease.LostCode"/> when the lease can't be confirmed. Until a renewal is due no database
    /// call is needed: the last confirmation still leaves more than half the lease.
    /// </summary>
    public Task EnsureHeldAsync(CancellationToken cancellationToken) =>
        time.GetUtcNow() - _confirmedAt < timing.RenewAfter ? Task.CompletedTask : RenewAsync(cancellationToken);

    /// <summary>Renews now, due or not, so the whole lease lies ahead; throws <see cref="JobLease.LostCode"/> when it can't.</summary>
    public async Task RenewAsync(CancellationToken cancellationToken)
    {
        var askedAt = time.GetUtcNow();
        bool renewed;
        try
        {
            renewed = await runner.RunAsync<JobLeases, bool>(
                (leases, ct) => leases.RenewAsync(leaseName, _ownerId, timing.Duration, ct), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            // Unconfirmed counts as lost: the lease may expire and pass to another process during the next write.
            throw Lost(error.GetType().Name);
        }

        if (!renewed)
        {
            throw Lost(TakenOver);
        }

        _confirmedAt = askedAt;
    }

    public Task ReleaseAsync(CancellationToken cancellationToken) =>
        runner.RunAsync<JobLeases>((leases, ct) => leases.ReleaseAsync(leaseName, _ownerId, ct), cancellationToken);

    public static bool IsLost(Exception error) => error is DomainException { Code: JobLease.LostCode };

    private DomainException Lost(string cause)
    {
        LostCause = cause;
        return new DomainException(JobLease.LostCode, DomainErrorKind.Conflict, "The job lease is no longer this run's, so the run stopped before its next write.");
    }
}
