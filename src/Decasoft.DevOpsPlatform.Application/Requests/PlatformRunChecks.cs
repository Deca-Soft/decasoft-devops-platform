using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Settings;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <summary>What Run read about a request: who may press it, and the approved version's preview it compares Azure with.</summary>
/// <param name="Approvers">The people who approved the latest version.</param>
/// <param name="LastApprovedAtUtc">When the latest version's last approval was given; null without one.</param>
internal sealed record RunFacts(
    int RequesterUserId, int EnvironmentId, ChangeRequestStatus Status, int Version, int VersionCount, string? LatestBundleHash, List<int> Approvers, DateTimeOffset? LastApprovedAtUtc);

/// <param name="Changes">As the preview stored them: never an ignored resource, at most <see cref="PreviewRun.MaxStoredChanges"/>.</param>
internal sealed record ApprovedPreview(
    PreviewRunStatus Status, DateTimeOffset ExpiresAtUtc, DateTimeOffset? FinishedAtUtc, string BundleHash, string Deployment, int ChangesOmitted, List<PreviewChange> Changes);

/// <summary>
/// The checks Run makes at the moment it is pressed, before anything is written (Sebs, DOP-170 comment 10173): the platform
/// execution switch read now, the approvals the environment needs now, the exact bytes about to run hashed again, and a fresh
/// what-if compared with the preview the approval saw. None writes; a check that could not run refuses with
/// <see cref="PlatformRunCodes.CouldNotCheck"/>.
/// </summary>
public sealed class PlatformRunChecks(
    IChangeRequestRepository requests,
    IPreviewRunRepository previews,
    IProjectEnvironmentRepository environments,
    TemplateGate gate,
    PreviewExecution preview,
    SettingStore settings,
    TimeProvider time)
{
    // Property access and constructors only: the repository translates these to SQL.
    internal static readonly Expression<Func<ChangeRequest, RunFacts>> FactsOf = r => new RunFacts(
        r.RequesterUserId,
        r.EnvironmentId,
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

    /// <summary>The approvals the environment needs now (docs/18 #12): production needs two approvers, otherwise one.</summary>
    /// <returns>Whether the environment is production now.</returns>
    /// <exception cref="DomainException"><see cref="ChangeRequestErrorCodes.ApprovalsMissing"/>; <see cref="ChangeRequestErrorCodes.EnvironmentNotFound"/>.</exception>
    internal async Task<bool> RequireApprovalsAsync(RunFacts facts, CancellationToken cancellationToken)
    {
        var isProduction = await environments.GetAsync(facts.EnvironmentId, e => (bool?)e.IsProduction, cancellationToken).ConfigureAwait(false)
            ?? throw ChangeRequest.EnvironmentNotFoundError();
        if (facts.Approvers.Distinct().Count() < (isProduction ? 2 : 1))
        {
            throw new DomainException(
                ChangeRequestErrorCodes.ApprovalsMissing, DomainErrorKind.Rule, "The approved version has fewer approvals than its environment needs now.");
        }

        return isProduction;
    }

    /// <summary>Whether the version's latest preview is no longer the one its approval saw, so Run can't compare Azure with it.</summary>
    internal async Task<bool> ApprovedPreviewGoneAsync(int changeRequestId, RunFacts facts, CancellationToken cancellationToken) =>
        !IsApprovedPreview(await previews.GetLatestForVersionAsync(changeRequestId, facts.VersionCount, PreviewOf, cancellationToken).ConfigureAwait(false), facts);

    /// <summary>
    /// Rebuilds the approved version's bundle from what its preview stored, hashes it again, and compares a fresh what-if with that
    /// preview.
    /// </summary>
    /// <exception cref="DomainException">
    /// <see cref="PlatformRunCodes.ApprovedPreviewMissing"/>, <see cref="PlatformRunCodes.BundleChanged"/>,
    /// <see cref="PlatformRunCodes.ResourceExists"/>, <see cref="PlatformRunCodes.AzureChanged"/>,
    /// <see cref="PlatformRunCodes.DeletesWhatTheBlueprintKeeps"/> or <see cref="PlatformRunCodes.CouldNotCheck"/>.
    /// </exception>
    internal async Task CheckBundleAndAzureAsync(int changeRequestId, RunFacts facts, CancellationToken cancellationToken)
    {
        var approved = await previews.GetLatestForVersionAsync(changeRequestId, facts.VersionCount, PreviewOf, cancellationToken).ConfigureAwait(false);
        if (!IsApprovedPreview(approved, facts))
        {
            throw Refused(PlatformRunCodes.ApprovedPreviewMissing, DomainErrorKind.Rule, "The version's latest preview is not the one its approval saw.");
        }

        RebuildBundle(gate, approved!.Deployment, facts.LatestBundleHash);
        var (inputs, stackSettings) = PreviewDeployment.Read(approved.Deployment);
        var prepared = PreparedDeployment.Prepare(gate, inputs);
        PreviewResult fresh;
        try
        {
            fresh = await preview.PreviewAsync(prepared, stackSettings, cancellationToken).ConfigureAwait(false);
        }
        catch (PreviewFailedException error) when (error.FailureCode == PreviewFailureCodes.DeletesWhatTheBlueprintKeeps)
        {
            throw Refused(PlatformRunCodes.DeletesWhatTheBlueprintKeeps, DomainErrorKind.Rule, "The version would now delete a resource the blueprint keeps; nothing ran.");
        }
        catch (PreviewFailedException)
        {
            throw Refused(PlatformRunCodes.CouldNotCheck, DomainErrorKind.Conflict, "Azure couldn't be compared with the approved preview; nothing ran.");
        }

        if (PlatformRunComparison.Compare(approved.Changes, approved.ChangesOmitted, fresh.Changes) is { } refusal)
        {
            throw Refused(refusal, refusal == PlatformRunCodes.CouldNotCheck ? DomainErrorKind.Conflict : DomainErrorKind.Rule, "Azure no longer matches the approved preview.");
        }
    }

    /// <summary>The approved deployment as its preview stored it, rebuilt through today's gate and hashed again.</summary>
    /// <exception cref="DomainException"><see cref="PlatformRunCodes.BundleChanged"/> when it doesn't rebuild, or hashes to anything but <paramref name="approvedHash"/>.</exception>
    internal static ApprovalBundle RebuildBundle(TemplateGate gate, string deployment, string? approvedHash)
    {
        ApprovalBundle bundle;
        PreparedDeployment prepared;
        StackSettings stackSettings;
        try
        {
            (var inputs, stackSettings) = PreviewDeployment.Read(deployment);
            prepared = PreparedDeployment.Prepare(gate, inputs);
            DeploymentScriptGenerator.DemandDeployable(prepared, stackSettings);
            bundle = ApprovalBundle.Create(prepared, stackSettings, DeploymentScriptGenerator.Version);
        }
        catch (DomainException)
        {
            // The stored deployment no longer passes the gate it passed when approved: what would run is not what was approved.
            throw Refused(PlatformRunCodes.BundleChanged, DomainErrorKind.Conflict, "The approved deployment can't be rebuilt as it was approved.");
        }

        if (!string.Equals(bundle.Sha256, approvedHash, StringComparison.Ordinal))
        {
            throw Refused(PlatformRunCodes.BundleChanged, DomainErrorKind.Conflict, "What would run no longer hashes to the approved bundle.");
        }

        return bundle;
    }

    // The preview the approval saw: the latest, succeeded with the approved hash before the last approval was given.
    private bool IsApprovedPreview(ApprovedPreview? approved, RunFacts facts) =>
        approved is not null
        && PreviewRun.StatusAt(approved.Status, approved.ExpiresAtUtc, time.GetUtcNow()) == PreviewRunStatus.Succeeded
        && string.Equals(approved.BundleHash, facts.LatestBundleHash, StringComparison.Ordinal)
        && approved.FinishedAtUtc is { } finished && facts.LastApprovedAtUtc is { } approvedAt && finished <= approvedAt;

    private static DomainException Refused(string code, DomainErrorKind kind, string message) => new(code, kind, message);
}
/// <summary>Azure's what-if now against the approved preview (DOP-170 comment 10173), both without ignored resources.</summary>
internal static class PlatformRunComparison
{
    /// <returns>Null when they match; otherwise the code Run refuses with.</returns>
    public static string? Compare(IReadOnlyList<PreviewChange> approved, int approvedOmitted, IReadOnlyList<PredictedChange> fresh)
    {
        var now = fresh.Where(change => change.Kind != PredictedChangeKind.Ignore).ToList();
        // A change the preview counted but didn't store can't be compared, so the check didn't run whole.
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
