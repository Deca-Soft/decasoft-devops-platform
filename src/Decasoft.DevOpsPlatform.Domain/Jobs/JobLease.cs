using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Jobs;

/// <summary>
/// Which process may run a background job until <see cref="ExpiresAtUtc"/>. Taken, renewed and released only through
/// the conditional updates of <see cref="IJobLeaseRepository"/>, which also increment <see cref="Version"/>: never
/// loaded and saved, so two processes can't both decide they hold it.
/// </summary>
public sealed class JobLease
{
    public const int NameMaxLength = 64;

    public const string LostCode = "job.lease_lost";

    private JobLease()
    {
    }

    public int Id { get; private set; }

    public string Name { get; private set; } = string.Empty;

    /// <summary>Created by each run of the job, so a run never mistakes another run's lease for its own.</summary>
    public Guid OwnerId { get; private set; }

    public DateTimeOffset ExpiresAtUtc { get; private set; }

    public int Version { get; private set; }

    public static JobLease Take(string name, Guid ownerId, DateTimeOffset expiresAtUtc)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > NameMaxLength)
        {
            throw new DomainException("job.lease_name_invalid", DomainErrorKind.Validation, $"A job lease needs a name of at most {NameMaxLength} characters.");
        }

        if (ownerId == Guid.Empty)
        {
            throw new DomainException("job.lease_owner_required", DomainErrorKind.Validation, "A job lease needs an owner.");
        }

        return new JobLease
        {
            Name = name,
            OwnerId = ownerId,
            ExpiresAtUtc = expiresAtUtc.ToUniversalTime(),
        };
    }
}
