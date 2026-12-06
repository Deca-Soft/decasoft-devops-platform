using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Jobs;

/// <summary>Changed only by the conditional updates of <see cref="IJobLeaseRepository"/>, never loaded and saved: two processes can't both hold it.</summary>
public sealed class JobLease
{
    public const int NameMaxLength = 64;

    public const string LostCode = "job.lease_lost";

    private JobLease()
    {
    }

    public int Id { get; private set; }

    public string Name { get; private set; } = string.Empty;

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
