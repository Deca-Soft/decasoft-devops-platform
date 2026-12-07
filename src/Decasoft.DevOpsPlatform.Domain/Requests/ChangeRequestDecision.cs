namespace Decasoft.DevOpsPlatform.Domain.Requests;

public enum ChangeRequestOutcome
{
    Approved = 1,
    Rejected = 2,
}

/// <summary>
/// An approver's decision on one version, in an append-only ledger. The database itself refuses a decision by the
/// requester, a second one by the same approver on a version, or one on a version number and bundle hash the request doesn't
/// have (docs/18 #12, #14).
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

    /// <summary>
    /// Whether the environment was production at the decision, so the version needed two approvals. Nullable only because a
    /// ledger table takes no new non-nullable column; every decision sets it.
    /// </summary>
    public bool? ProductionRuleApplied { get; private set; }

    internal static ChangeRequestDecision Create(ChangeRequest request, Guid creationKey, ChangeRequestOutcome outcome, int approverUserId, bool isProduction, DateTimeOffset decidedAtUtc) =>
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
            ProductionRuleApplied = isProduction,
        };
}
