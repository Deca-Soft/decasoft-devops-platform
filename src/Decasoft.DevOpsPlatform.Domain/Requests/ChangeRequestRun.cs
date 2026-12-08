namespace Decasoft.DevOpsPlatform.Domain.Requests;

/// <summary>
/// A run of an approved version, as Mark as run records it: a person says they ran the version's scripts by hand, which the
/// platform can't prove (docs/07 §5). Inserted once through the request; the database refuses a second run with the same
/// request, version and attempt.
/// </summary>
public sealed class ChangeRequestRun
{
    public const int MaxAttemptsPerVersion = 20;

    private ChangeRequestRun()
    {
    }

    public int Id { get; private set; }

    public int ChangeRequestId { get; private set; }

    public Guid CreationKey { get; private set; }

    public int VersionNumber { get; private set; }

    /// <summary>The version's bundle hash: what was approved and is said to have run.</summary>
    public string BundleHash { get; private set; } = string.Empty;

    /// <summary>1 for a version's first run.</summary>
    public int Attempt { get; private set; }

    public int MarkedByUserId { get; private set; }

    public DateTimeOffset MarkedAtUtc { get; private set; }

    internal static ChangeRequestRun Create(ChangeRequest request, Guid creationKey, int attempt, int markedByUserId, DateTimeOffset markedAtUtc) =>
        new()
        {
            ChangeRequestId = request.Id,
            CreationKey = creationKey,
            VersionNumber = request.VersionCount,
            BundleHash = request.LatestBundleHash ?? throw new InvalidOperationException("A run needs a version."),
            Attempt = attempt,
            MarkedByUserId = markedByUserId,
            MarkedAtUtc = markedAtUtc.ToUniversalTime(),
        };
}
