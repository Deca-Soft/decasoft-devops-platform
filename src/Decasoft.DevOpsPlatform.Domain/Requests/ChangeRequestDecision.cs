namespace Decasoft.DevOpsPlatform.Domain.Requests;

public enum ChangeRequestOutcome
{
    Approved = 1,
    Rejected = 2,
}

/// <summary>
/// An approver's decision on one version, bound to that version's bundle hash. Insert-only: the table is an append-only
/// ledger. The requester is copied here so the database itself refuses a decision by the requester (docs/18 #14).
/// </summary>
public sealed class ChangeRequestDecision
{
    private ChangeRequestDecision()
    {
    }

    public int Id { get; private set; }

    public int ChangeRequestId { get; private set; }

    public Guid CreationKey { get; private set; }

    public ChangeRequestOutcome Outcome { get; private set; }

    public int VersionNumber { get; private set; }

    public string BundleHash { get; private set; } = string.Empty;

    public int ApproverUserId { get; private set; }

    public int RequesterUserId { get; private set; }

    public DateTimeOffset DecidedAtUtc { get; private set; }

    internal static ChangeRequestDecision Create(ChangeRequest request, Guid creationKey, ChangeRequestOutcome outcome, int approverUserId, DateTimeOffset decidedAtUtc) =>
        new()
        {
            ChangeRequestId = request.Id,
            CreationKey = creationKey,
            Outcome = outcome,
            VersionNumber = request.VersionCount,
            BundleHash = request.LatestBundleHash ?? throw new InvalidOperationException("A decision needs a version."),
            ApproverUserId = approverUserId,
            RequesterUserId = request.RequesterUserId,
            DecidedAtUtc = decidedAtUtc.ToUniversalTime(),
        };
}
