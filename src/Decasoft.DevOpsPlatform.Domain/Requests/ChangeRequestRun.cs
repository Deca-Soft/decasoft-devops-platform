namespace Decasoft.DevOpsPlatform.Domain.Requests;

/// <summary>Who ran an approved version: a person by hand (Mark as run), or the platform when an Admin pressed Run (DOP-170).</summary>
public enum ChangeRequestRunKind
{
    Manual = 1,
    Platform = 2,
}

/// <summary>
/// An attempt to run an approved version. Mark as run records it as run: a person says they ran the version's scripts by hand,
/// which the platform can't prove (docs/07 §5); Run records that the platform started the deployment. Retry inserts the next
/// attempt not run yet, and Mark as run or Run then marks that one. Inserted once through the request; the database refuses a
/// second run with the same request, version and attempt.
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

    /// <summary>Null while the attempt is not run yet.</summary>
    public ChangeRequestRunKind? Kind { get; private set; }

    /// <summary>Who marked the run, or who pressed Run for a platform run. Null while the attempt is not run yet.</summary>
    public int? MarkedByUserId { get; private set; }

    /// <summary>Null while the attempt is not run yet.</summary>
    public DateTimeOffset? MarkedAtUtc { get; private set; }

    internal static ChangeRequestRun Create(ChangeRequest request, ChangeRequestRunKind kind, Guid creationKey, int attempt, int markedByUserId, DateTimeOffset markedAtUtc)
    {
        var run = CreateNotRun(request, creationKey, attempt);
        run.Mark(kind, markedByUserId, markedAtUtc);
        return run;
    }

    internal static ChangeRequestRun CreateNotRun(ChangeRequest request, Guid creationKey, int attempt) =>
        new()
        {
            ChangeRequestId = request.Id,
            CreationKey = creationKey,
            VersionNumber = request.VersionCount,
            BundleHash = request.LatestBundleHash ?? throw new InvalidOperationException("A run needs a version."),
            Attempt = attempt,
        };

    internal void Mark(ChangeRequestRunKind kind, int markedByUserId, DateTimeOffset markedAtUtc)
    {
        if (MarkedAtUtc is not null)
        {
            throw new InvalidOperationException("The attempt was already marked as run.");
        }

        Kind = kind;
        MarkedByUserId = markedByUserId;
        MarkedAtUtc = markedAtUtc.ToUniversalTime();
    }

    internal void Unmark()
    {
        Kind = null;
        MarkedByUserId = null;
        MarkedAtUtc = null;
    }
}
