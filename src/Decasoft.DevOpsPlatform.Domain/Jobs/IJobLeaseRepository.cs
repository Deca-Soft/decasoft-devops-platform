namespace Decasoft.DevOpsPlatform.Domain.Jobs;

public interface IJobLeaseRepository
{
    void Add(JobLease lease);

    /// <summary>Null when the job has no row yet.</summary>
    Task<DateTimeOffset?> GetExpiryAsync(string name, CancellationToken cancellationToken);

    /// <summary>
    /// At once, not on save: gives the lease to <paramref name="ownerId"/> when it expired at or before
    /// <paramref name="nowUtc"/> or is already theirs. False when the row is missing or another owner holds it.
    /// </summary>
    Task<bool> TryTakeAsync(string name, Guid ownerId, DateTimeOffset nowUtc, DateTimeOffset expiresAtUtc, CancellationToken cancellationToken);

    /// <summary>
    /// At once, not on save: moves the expiry only while <paramref name="ownerId"/> still holds the lease. Expired but
    /// not taken still counts as held: nobody else ran in between.
    /// </summary>
    Task<bool> TryExtendAsync(string name, Guid ownerId, DateTimeOffset expiresAtUtc, CancellationToken cancellationToken);
}
