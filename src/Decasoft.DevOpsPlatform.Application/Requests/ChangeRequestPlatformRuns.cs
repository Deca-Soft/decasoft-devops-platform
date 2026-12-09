using Decasoft.DevOpsPlatform.Application.Azure.Executions;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <param name="CommandKey">Created by the page once per click: a repeated Run starts and deploys once.</param>
/// <param name="BundleHash">The approved bundle hash the Admin was shown.</param>
public sealed record RunRequestCommand(Guid CommandKey, int ChangeRequestId, int ExpectedVersion, string BundleHash);

public enum PlatformRunOutcome
{
    /// <summary>Azure reported the deployment done; the verification after it decides Verified or Failed.</summary>
    Succeeded = 1,

    /// <summary>Azure refused or failed the deployment, or the execution identity could not sign in; the verification shows what Azure holds.</summary>
    Failed = 2,

    /// <summary>An earlier press with the same key started this run; it deploys and records the result.</summary>
    AlreadyStarted = 3,
}

/// <param name="ExecutionOn">The platform execution switch, as it is now.</param>
/// <param name="MayRun">Whether the request's page offers Run to the reader; Run itself checks everything again.</param>
public sealed record PlatformRunAccess(bool ExecutionOn, bool MayRun);

/// <summary>
/// Run (phase 3, DOP-170; docs/01 "Modos de ejecución"): the platform deploys an approved version when an Admin who approved it
/// presses Run, with a step-up verification for that request and bundle, while the platform execution switch is on. Nothing else
/// runs a deployment: no job, timer or agent reaches <see cref="IDeploymentExecutor"/>.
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
    /// Checks, in order: the switch, the request and who presses Run, the exact bundle that will run, and Azure against the
    /// approved preview. Then the start is audited and saved, the deployment runs, and its answer and the verification after it are
    /// recorded. A cancellation while Azure deploys leaves the run started and not finished: Verify again checks it later.
    /// </summary>
    /// <exception cref="DomainException">
    /// Forbidden for anyone but an Admin, or without a step-up verification for this request and bundle;
    /// <see cref="PlatformRunCodes.ExecutionOff"/>; the refusals of <see cref="PlatformRunChecks.RequireRunnableAsync"/> and
    /// <see cref="PlatformRunChecks.CheckBundleAndAzureAsync"/>; <see cref="ChangeRequestErrorCodes.ApprovalsMissing"/> when the version
    /// has fewer approvals than its environment needs now (docs/18 #12).
    /// </exception>
    public async Task<PlatformRunOutcome> RunRequestAsync(RunRequestCommand command, CancellationToken cancellationToken)
    {
        var roles = await guard.DemandAsync(AppAction.RunRequest, StepUpFor(command), cancellationToken).ConfigureAwait(false);
        await checks.RequireExecutionOnAsync(cancellationToken).ConfigureAwait(false);
        var scope = visibility.ResolveRequests(roles);
        var facts = await checks.RequireRunnableAsync(command, user.UserId, scope, cancellationToken).ConfigureAwait(false);
        var bundle = await checks.CheckBundleAndAzureAsync(command.ChangeRequestId, facts, cancellationToken).ConfigureAwait(false);

        if (!await recorder.StartAsync(command, user.UserId, scope, cancellationToken).ConfigureAwait(false))
        {
            return PlatformRunOutcome.AlreadyStarted;
        }

        string outcomeCode;
        try
        {
            await executor.DeployAsync(bundle, cancellationToken).ConfigureAwait(false);
            outcomeCode = PlatformRunCodes.Succeeded;
        }
        catch (ExecutionFailedException error)
        {
            outcomeCode = error.FailureCode;
        }

        await recorder.FinishAsync(command, user.UserId, outcomeCode, cancellationToken).ConfigureAwait(false);
        return outcomeCode == PlatformRunCodes.Succeeded ? PlatformRunOutcome.Succeeded : PlatformRunOutcome.Failed;
    }

    /// <summary>Whether a request's page offers Run to the reader now: an Admin who approved the approved version, with the switch on.</summary>
    public async Task<PlatformRunAccess> GetAccessAsync(int changeRequestId, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        if (!authorizer.IsAllowed(AppAction.RunRequest))
        {
            return new PlatformRunAccess(ExecutionOn: false, MayRun: false);
        }

        if (!await checks.IsExecutionOnAsync(cancellationToken).ConfigureAwait(false))
        {
            return new PlatformRunAccess(ExecutionOn: false, MayRun: false);
        }

        var facts = await checks.ReadAsync(changeRequestId, visibility.ResolveRequests(), cancellationToken).ConfigureAwait(false);
        return new PlatformRunAccess(ExecutionOn: true, facts is { Status: ChangeRequestStatus.Approved } && facts.Approvers.Contains(user.UserId));
    }

    /// <summary>What the Admin verifies for: this request's bundle, so the verification runs no other request or bundle.</summary>
    public static StepUpSubject StepUpFor(RunRequestCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return StepUpSubject.Run(command.ChangeRequestId, command.BundleHash);
    }
}
