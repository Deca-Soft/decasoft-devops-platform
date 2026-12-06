using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Jobs;

namespace Decasoft.DevOpsPlatform.Application.Jobs;

/// <summary>How long a job's lease lasts and how often a run renews it.</summary>
public sealed record JobLeaseTiming
{
    public static readonly TimeSpan MinimumDuration = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan MaximumDuration = TimeSpan.FromDays(1);

    public static readonly TimeSpan MinimumRenewAfter = TimeSpan.FromSeconds(5);

    /// <param name="renewAfter">At most half of <paramref name="duration"/>, so every write starts with at least half the lease left.</param>
    public JobLeaseTiming(TimeSpan duration, TimeSpan renewAfter)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(duration, MinimumDuration);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(duration, MaximumDuration);
        ArgumentOutOfRangeException.ThrowIfLessThan(renewAfter, MinimumRenewAfter);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(renewAfter, duration / 2);
        Duration = duration;
        RenewAfter = renewAfter;
    }

    public TimeSpan Duration { get; }

    public TimeSpan RenewAfter { get; }
}

/// <summary>
/// Each call is safe to repeat: taking or extending a lease one already holds changes only its expiry, and a retried
/// insert that had committed finds its own row.
/// </summary>
public sealed class JobLeases(IJobLeaseRepository leases, IUnitOfWork unitOfWork, TimeProvider time)
{
    public async Task<bool> TryAcquireAsync(string jobName, Guid ownerId, TimeSpan duration, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobName);

        var now = time.GetUtcNow();
        if (await leases.TryTakeAsync(jobName, ownerId, now, now + duration, cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        if (await leases.ExistsAsync(jobName, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        leases.Add(JobLease.Take(jobName, ownerId, now + duration));
        try
        {
            await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DomainException error) when (error.Code == PersistenceErrorCodes.DuplicateKey)
        {
            // Another process inserted the job's row first, or a retried commit had already inserted ours.
            return await leases.TryTakeAsync(jobName, ownerId, now, now + duration, cancellationToken).ConfigureAwait(false);
        }
    }

    public Task<bool> RenewAsync(string jobName, Guid ownerId, TimeSpan duration, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobName);
        return leases.TryExtendAsync(jobName, ownerId, time.GetUtcNow() + duration, cancellationToken);
    }

    /// <summary>Ends the lease now if it is still the owner's, so another process doesn't wait for it to expire.</summary>
    public Task ReleaseAsync(string jobName, Guid ownerId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobName);
        return leases.TryExtendAsync(jobName, ownerId, time.GetUtcNow(), cancellationToken);
    }
}
