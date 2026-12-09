using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Settings;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <summary>What Run read about a request: who may press it, and the approved version's preview it compares Azure with.</summary>
/// <param name="Approvers">The people who approved the latest version.</param>
/// <param name="LastApprovedAtUtc">When the latest version's last approval was given; null without one.</param>
internal sealed record RunFacts(
    int RequesterUserId, ChangeRequestStatus Status, int Version, int VersionCount, string? LatestBundleHash, List<int> Approvers, DateTimeOffset? LastApprovedAtUtc);

/// <param name="Changes">As the preview stored them: never an ignored resource, at most <see cref="PreviewRun.MaxStoredChanges"/>.</param>
internal sealed record ApprovedPreview(
    PreviewRunStatus Status, DateTimeOffset ExpiresAtUtc, DateTimeOffset? FinishedAtUtc, string BundleHash, string Deployment, int ChangesOmitted, List<PreviewChange> Changes);

/// <summary>
/// The checks Run makes at the moment it is pressed, before anything is written (Sebs, DOP-170 comment 10173): the platform
/// execution switch read now, the exact bytes about to run hashed again, and a fresh what-if compared with the preview the
/// approval saw. None writes; a check that could not run refuses with <see cref="PlatformRunCodes.CouldNotCheck"/>.
/// </summary>
public sealed class PlatformRunChecks(
    IChangeRequestRepository requests, IPreviewRunRepository previews, TemplateGate gate, PreviewExecution preview, SettingStore settings, TimeProvider time)
{
    // Property access and constructors only: the repository translates these to SQL.
    internal static readonly Expression<Func<ChangeRequest, RunFacts>> FactsOf = r => new RunFacts(
        r.RequesterUserId,
        r.Status,
        r.Version,
        r.VersionCount,
        r.LatestBundleHash,
        r.Decisions.Where(d => d.VersionNumber == r.VersionCount && d.Outcome == ChangeRequestOutcome.Approved).Select(d => d.ApproverUserId).ToList(),
        r.Decisions.Where(d => d.VersionNumber == r.VersionCount && d.Outcome == ChangeRequestOutcome.Approved).Max(d => (DateTimeOffset?)d.DecidedAtUtc));

    private static readonly Expression<Func<PreviewRun, ApprovedPreview>> PreviewOf = p => new ApprovedPreview(
        p.Status, p.ExpiresAtUtc, p.FinishedAtUtc, p.BundleHash, p.Deployment, p.ChangesOmitted, p.Changes.Select(c => new PreviewChange(c.ResourceId, c.Kind)).ToList());

    /// <summary>The switch as it is now: turning it off stops even a request approved while it was on (docs/10 "When a change applies").</summary>
    public async Task<bool> IsExecutionOnAsync(CancellationToken cancellationToken) =>
        (await settings.ReadAsync(PlatformSettingDefinitions.PlatformExecution, cancellationToken).ConfigureAwait(false)).Value;

    /// <exception cref="DomainException"><see cref="PlatformRunCodes.ExecutionOff"/> while the switch is off.</exception>
    public async Task RequireExecutionOnAsync(CancellationToken cancellationToken)
    {
        if (!await IsExecutionOnAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new DomainException(PlatformRunCodes.ExecutionOff, DomainErrorKind.Rule, "Platform execution is off: nothing runs until an Admin turns it on.");
        }
    }

    internal Task<RunFacts?> ReadAsync(int changeRequestId, RequestScope scope, CancellationToken cancellationToken) =>
        requests.GetVisibleAsync(changeRequestId, scope, FactsOf, cancellationToken);

    /// <summary>
    /// The request as <paramref name="runnerUserId"/> may run it: approved, at the version and bundle the page showed, and approved
    /// by them. A request <paramref name="scope"/> doesn't see reads as not found.
    /// </summary>
    /// <exception cref="DomainException">
    /// <see cref="ChangeRequestErrorCodes.NotFound"/>; <see cref="ChangeRequestErrorCodes.NotAllowedInStatus"/>;
    /// <see cref="ChangeRequestErrorCodes.VersionConflict"/>; <see cref="ChangeRequestErrorCodes.BundleChanged"/>;
    /// <see cref="ChangeRequestErrorCodes.NotAnApprover"/> (Forbidden) for anyone who did not approve the latest version.
    /// </exception>
    internal async Task<RunFacts> RequireRunnableAsync(RunRequestCommand command, int runnerUserId, RequestScope scope, CancellationToken cancellationToken)
    {
        var facts = await requests.GetVisibleAsync(command.ChangeRequestId, scope, FactsOf, cancellationToken).ConfigureAwait(false) ?? throw ChangeRequest.NotFoundError();
        if (facts.Status != ChangeRequestStatus.Approved)
        {
            throw new DomainException(ChangeRequestErrorCodes.NotAllowedInStatus, DomainErrorKind.Rule, "Only an approved request is run.");
        }

        if (facts.Version != command.ExpectedVersion)
        {
            throw new DomainException(ChangeRequestErrorCodes.VersionConflict, DomainErrorKind.Conflict, "The change request changed after it was read.");
        }

        if (!string.Equals(facts.LatestBundleHash, command.BundleHash, StringComparison.Ordinal))
        {
            throw new DomainException(ChangeRequestErrorCodes.BundleChanged, DomainErrorKind.Conflict, "The request has a newer version than the one shown.");
        }

        if (!facts.Approvers.Contains(runnerUserId))
        {
            throw new DomainException(ChangeRequestErrorCodes.NotAnApprover, DomainErrorKind.Forbidden, "Only an approver of this version runs it.");
        }

        return facts;
    }

    /// <summary>
    /// Rebuilds the approved version's bundle from what its preview stored, hashes it again, and compares a fresh what-if with that
    /// preview. The bundle returned is the one whose hash was checked: its template and parameters are what runs.
    /// </summary>
    /// <exception cref="DomainException">
    /// <see cref="PlatformRunCodes.ApprovedPreviewMissing"/>, <see cref="PlatformRunCodes.BundleChanged"/>,
    /// <see cref="PlatformRunCodes.ResourceExists"/>, <see cref="PlatformRunCodes.AzureChanged"/> or <see cref="PlatformRunCodes.CouldNotCheck"/>.
    /// </exception>
    internal async Task<ApprovalBundle> CheckBundleAndAzureAsync(int changeRequestId, RunFacts facts, CancellationToken cancellationToken)
    {
        var approved = await previews.GetLatestForVersionAsync(changeRequestId, facts.VersionCount, PreviewOf, cancellationToken).ConfigureAwait(false);
        // The preview the approval saw: the latest, succeeded with the approved hash before the last approval was given.
        if (approved is null
            || PreviewRun.StatusAt(approved.Status, approved.ExpiresAtUtc, time.GetUtcNow()) != PreviewRunStatus.Succeeded
            || !string.Equals(approved.BundleHash, facts.LatestBundleHash, StringComparison.Ordinal)
            || approved.FinishedAtUtc is not { } finished || facts.LastApprovedAtUtc is not { } approvedAt || finished > approvedAt)
        {
            throw Refused(PlatformRunCodes.ApprovedPreviewMissing, DomainErrorKind.Rule, "The version's latest preview is not the one its approval saw.");
        }

        ApprovalBundle bundle;
        PreparedDeployment prepared;
        StackSettings stackSettings;
        try
        {
            (var inputs, stackSettings) = PreviewDeployment.Read(approved.Deployment);
            prepared = PreparedDeployment.Prepare(gate, inputs);
            DeploymentScriptGenerator.DemandDeployable(prepared, stackSettings);
            bundle = ApprovalBundle.Create(prepared, stackSettings, DeploymentScriptGenerator.Version);
        }
        catch (DomainException)
        {
            // The stored deployment no longer passes the gate it passed when approved: what would run is not what was approved.
            throw Refused(PlatformRunCodes.BundleChanged, DomainErrorKind.Conflict, "The approved deployment can't be rebuilt as it was approved.");
        }

        if (!string.Equals(bundle.Sha256, facts.LatestBundleHash, StringComparison.Ordinal))
        {
            throw Refused(PlatformRunCodes.BundleChanged, DomainErrorKind.Conflict, "What would run no longer hashes to the approved bundle.");
        }

        PreviewResult fresh;
        try
        {
            fresh = await preview.PreviewAsync(prepared, stackSettings, cancellationToken).ConfigureAwait(false);
        }
        catch (PreviewFailedException)
        {
            throw Refused(PlatformRunCodes.CouldNotCheck, DomainErrorKind.Conflict, "Azure couldn't be compared with the approved preview; nothing ran.");
        }

        if (PlatformRunComparison.Compare(approved.Changes, approved.ChangesOmitted, fresh.Changes) is { } refusal)
        {
            throw Refused(refusal, refusal == PlatformRunCodes.CouldNotCheck ? DomainErrorKind.Conflict : DomainErrorKind.Rule, "Azure no longer matches the approved preview.");
        }

        return bundle;
    }

    private static DomainException Refused(string code, DomainErrorKind kind, string message) => new(code, kind, message);
}

/// <summary>Azure's what-if now against the approved preview (DOP-170 comment 10173), both without ignored resources.</summary>
internal static class PlatformRunComparison
{
    /// <returns>Null when they match; otherwise the code Run refuses with.</returns>
    public static string? Compare(IReadOnlyList<PreviewChange> approved, int approvedOmitted, IReadOnlyList<PredictedChange> fresh)
    {
        var now = fresh.Where(change => change.Kind != PredictedChangeKind.Ignore).ToList();
        // A change the preview counted but didn't store can't be compared: the check couldn't run whole (invariant 16).
        if (approvedOmitted > 0 || now.Any(change => change.ResourceId is not { Length: > 0 and <= PreviewRun.ResourceIdMaxLength }))
        {
            return PlatformRunCodes.CouldNotCheck;
        }

        var before = ByResource(approved.Select(change => (change.ResourceId, change.Kind)));
        var after = ByResource(now.Select(change => (change.ResourceId, PreviewRuns.Map(change.Kind))));
        if (before is null || after is null)
        {
            return PlatformRunCodes.AzureChanged;
        }

        if (before.Any(change => change.Value == PreviewChangeKind.Create && after.TryGetValue(change.Key, out var kind) && kind != PreviewChangeKind.Create))
        {
            return PlatformRunCodes.ResourceExists;
        }

        return before.Count == after.Count && before.All(change => after.TryGetValue(change.Key, out var kind) && kind == change.Value) ? null : PlatformRunCodes.AzureChanged;
    }

    // Azure resource IDs ignore case. The same resource twice with two different changes can't be compared one to one.
    private static Dictionary<string, PreviewChangeKind>? ByResource(IEnumerable<(string ResourceId, PreviewChangeKind Kind)> changes)
    {
        var byResource = new Dictionary<string, PreviewChangeKind>(StringComparer.OrdinalIgnoreCase);
        foreach (var (resourceId, kind) in changes)
        {
            if (byResource.TryGetValue(resourceId, out var seen) && seen != kind)
            {
                return null;
            }

            byResource[resourceId] = kind;
        }

        return byResource;
    }
}
