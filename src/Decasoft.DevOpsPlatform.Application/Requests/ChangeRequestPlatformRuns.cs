using Decasoft.DevOpsPlatform.Application.Azure.Executions;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <param name="CommandKey">Created by the page once per click: a repeated Run queues one run.</param>
/// <param name="BundleHash">The approved bundle hash the Admin was shown.</param>
public sealed record RunRequestCommand(Guid CommandKey, int ChangeRequestId, int ExpectedVersion, string BundleHash);

/// <summary>The request's newest platform run, as a reader sees it now.</summary>
/// <param name="Status">An open run past its expiry reads as not finished.</param>
/// <param name="Outcome">A <see cref="PlatformRunCodes"/> code once it ended.</param>
/// <param name="AzureErrorCode">Azure's code for a deployment that failed or was refused; never its message.</param>
public sealed record PlatformRunDto(int VersionNumber, int Attempt, PlatformRunStatus Status, bool DeploymentSent, string? Outcome, string? AzureErrorCode);

/// <param name="ExecutionOn">The platform execution switch, as it is now.</param>
/// <param name="MayRun">Whether the request's page offers Run to the reader; Run itself checks everything again.</param>
/// <param name="Blocked">Why an approved request can't be run as it stands, for an Admin who approved it; null otherwise.</param>
/// <param name="LatestRun">The request's newest platform run, for every reader of the request; null when it has none.</param>
public sealed record PlatformRunAccess(bool ExecutionOn, bool MayRun, string? Blocked = null, PlatformRunDto? LatestRun = null);

/// <summary>
/// Run (phase 3, DOP-170; docs/01 "Modos de ejecución"): an Admin who approved a version presses Run, with a step-up verification
/// for that request and bundle, while the platform execution switch is on. The command checks, then queues the run in one
/// transaction and returns; the preview job deploys it (<see cref="PlatformRunWorker"/>). Nothing else queues a deployment.
/// </summary>
public sealed class ChangeRequestPlatformRuns(
    IActionGuard guard,
    IAuthorizer authorizer,
    IVisibleScopeResolver visibility,
    ICurrentUser user,
    PlatformRunChecks checks,
    PlatformRunRecorder recorder,
    IDeploymentExecutor executor)
{
    /// <summary>
    /// After the verification, in order: the key (a repeat of a queued run answers as queued), the switch, the request and who
    /// presses Run, the execution identity's sign-in, the approvals the environment needs now, the exact bundle that will run, and
    /// Azure against the approved preview. Then the start is audited and the run queued in one transaction, which reads the switch,
    /// the request and its approvals again.
    /// </summary>
    /// <exception cref="DomainException">
    /// Forbidden for anyone but an Admin, or without a step-up verification for this request and bundle;
    /// <see cref="PlatformRunCodes.ExecutionOff"/>; <see cref="PlatformRunCodes.IdentityUnavailable"/>, with nothing changed; the
    /// refusals of <see cref="PlatformRunChecks.RequireRunnableAsync"/>, <see cref="PlatformRunChecks.RequireApprovalsAsync"/> and
    /// <see cref="PlatformRunChecks.CheckBundleAndAzureAsync"/>; <see cref="PlatformRunCodes.CheckStillOpen"/>.
    /// </exception>
    public async Task RunRequestAsync(RunRequestCommand command, CancellationToken cancellationToken)
    {
        var roles = await guard.DemandAsync(AppAction.RunRequest, StepUpFor(command), cancellationToken).ConfigureAwait(false);
        if (await recorder.QueuedBeforeAsync(command, user.UserId, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await checks.RequireExecutionOnAsync(cancellationToken).ConfigureAwait(false);
        var scope = visibility.ResolveRequests(roles);
        var facts = await checks.RequireRunnableAsync(command, user.UserId, scope, cancellationToken).ConfigureAwait(false);
        try
        {
            await executor.CheckSignInAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ExecutionFailedException)
        {
            throw new DomainException(PlatformRunCodes.IdentityUnavailable, DomainErrorKind.Rule, "The platform's deployment identity couldn't sign in; nothing reached Azure.");
        }

        await checks.RequireApprovalsAsync(facts, cancellationToken).ConfigureAwait(false);
        await checks.CheckBundleAndAzureAsync(command.ChangeRequestId, facts, cancellationToken).ConfigureAwait(false);
        await recorder.StartAsync(command, user.UserId, scope, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether a request's page offers Run to the reader now: an Admin who approved the approved version, with the switch on, while
    /// the version's latest preview is still the one the approval saw. Every reader of the request sees its newest platform run.
    /// </summary>
    public async Task<PlatformRunAccess> GetAccessAsync(int changeRequestId, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        var facts = await checks.ReadAsync(changeRequestId, visibility.ResolveRequests(), cancellationToken).ConfigureAwait(false);
        if (facts is null)
        {
            return new PlatformRunAccess(ExecutionOn: false, MayRun: false);
        }

        var latest = await recorder.ReadLatestRunAsync(changeRequestId, cancellationToken).ConfigureAwait(false);
        if (!authorizer.IsAllowed(AppAction.RunRequest) || !await checks.IsExecutionOnAsync(cancellationToken).ConfigureAwait(false))
        {
            return new PlatformRunAccess(ExecutionOn: false, MayRun: false, LatestRun: latest);
        }

        if (facts.Status != ChangeRequestStatus.Approved || !facts.Approvers.Contains(user.UserId))
        {
            return new PlatformRunAccess(ExecutionOn: true, MayRun: false, LatestRun: latest);
        }

        var blocked = await checks.ApprovedPreviewGoneAsync(changeRequestId, facts, cancellationToken).ConfigureAwait(false) ? PlatformRunCodes.ApprovedPreviewMissing : null;
        return new PlatformRunAccess(ExecutionOn: true, MayRun: blocked is null, blocked, latest);
    }

    /// <summary>What the Admin verifies for: this request's bundle, so the verification runs no other request or bundle.</summary>
    public static StepUpSubject StepUpFor(RunRequestCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return StepUpSubject.Run(command.ChangeRequestId, command.BundleHash);
    }
}
