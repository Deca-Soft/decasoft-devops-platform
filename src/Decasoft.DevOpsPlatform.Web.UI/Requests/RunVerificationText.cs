using System.Globalization;
using Decasoft.DevOpsPlatform.Application.Verifications;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

/// <summary>What the run panel says about a verification after a run (DOP-191). Azure's text never reaches it: only codes and IDs.</summary>
public static class RunVerificationText
{
    /// <param name="requestStatus">"Nothing was marked failed" is said only of a request still in Run.</param>
    public static string Headline(RunVerificationDto verification, ChangeRequestStatus requestStatus)
    {
        ArgumentNullException.ThrowIfNull(verification);
        var version = RequestText.Version(verification.VersionNumber);
        var notFailed = requestStatus == ChangeRequestStatus.Run ? " Nothing was marked failed." : string.Empty;
        return verification.Status switch
        {
            VerificationStatus.Queued => $"The check of the run of {version} is waiting to start.",
            VerificationStatus.Running => $"Checking Azure against what {version} deploys.",
            VerificationStatus.Verified => $"Verified: Azure holds what {version} deploys.",
            VerificationStatus.Differences => $"Failed: {Count(verification.DifferenceCount, "resource differs", "resources differ")} from what {version} deploys.",
            VerificationStatus.NotFinished when verification.FailureCode == VerificationNotFinishedReasons.NotStarted =>
                $"The check of the run of {version} didn't start before it expired, so nothing was checked. Verify again to check it.",
            VerificationStatus.NotFinished => $"The check of the run of {version} was stopped before it finished, so nothing was checked. Verify again to check it.",
            _ when verification.FailureCode == VerificationFailureCodes.NotComparable && verification.DifferenceCount > 0 =>
                $"Differences found; {Count(verification.NotComparableCount, "resource", "resources")} couldn't be compared.{notFailed}",
            _ => $"The run of {version} couldn't be checked: {Reason(verification)}{notFailed}",
        };
    }

    public static string Reason(RunVerificationDto verification)
    {
        ArgumentNullException.ThrowIfNull(verification);
        return verification.FailureCode switch
        {
            VerificationFailureCodes.AzureError when AzureRefusalText.IsMissingPermission(verification.AzureErrorCode) =>
                AzureRefusalText.MissingPermission(verification.AzureErrorCode!),
            VerificationFailureCodes.AzureError => verification.AzureErrorCode is { } code ? $"Azure refused the check ({code})." : "Azure refused the check.",
            VerificationFailureCodes.IdentityUnavailable => "the platform couldn't sign in to Azure. An Admin may need to check the preview identity.",
            VerificationFailureCodes.TimedOut => "Azure took too long to answer.",
            VerificationFailureCodes.BundleChanged or VerificationFailureCodes.DeploymentUnavailable => "the approved deployment can't be rebuilt to compare with.",
            VerificationFailureCodes.NotComparable => $"Azure couldn't compare {Count(verification.NotComparableCount, "resource", "resources")} of the template.",
            VerificationFailureCodes.DeploymentInProgress => "the deployment stack is still being deployed. Verify again once it finishes.",
            VerificationFailureCodes.DeploymentFailed => "the deployment stack didn't finish cleanly: it failed, was canceled, or has resources that failed to apply.",
            VerificationFailureCodes.DeploymentNotFound => "Azure has no deployment stack of this request, so the scripts may not have run.",
            VerificationFailureCodes.NothingCompared => "Azure compared no resource of the template.",
            VerificationFailureCodes.WhatIfDiagnostics => verification.AzureErrorCode is { } diagnostic
                ? $"Azure's comparison reported a problem ({diagnostic})."
                : "Azure's comparison reported a problem.",
            _ => "the check stopped with an error.",
        };
    }

    /// <summary>
    /// The run panel's line when it shows no verification: to a reader who doesn't see the deployment, only the request's status;
    /// otherwise, on Run, that nothing has checked the run, which is true only when no verification exists.
    /// </summary>
    public static string WithoutCheck(ChangeRequestStatus requestStatus, int versionNumber, bool showsDeployment)
    {
        var version = string.Create(CultureInfo.InvariantCulture, $"version {versionNumber}");
        return requestStatus switch
        {
            ChangeRequestStatus.Verified => $"Verified: the check found Azure holds what {version} deploys.",
            ChangeRequestStatus.Failed => $"Failed: the check found Azure differs from what {version} deploys.",
            _ when showsDeployment => $"Version {versionNumber.ToString(CultureInfo.InvariantCulture)} was marked as run. Nothing has checked the run yet.",
            _ => $"Version {versionNumber.ToString(CultureInfo.InvariantCulture)} was marked as run.",
        };
    }

    /// <param name="change">Its resource ID and path are Azure's text: shown as plain text only.</param>
    public static string Change(VerificationChangeDto change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var kind = change.Kind switch
        {
            PreviewChangeKind.Create => "missing, would be created",
            PreviewChangeKind.Delete => "would be deleted",
            PreviewChangeKind.Modify => "differs",
            _ => "not compared by Azure",
        };
        return change.PropertyPath is { } path ? $"{kind}: {path} ({PropertyChange(change.PropertyChange)})" : kind;
    }

    public static string NotCompared(int count) => $"{Count(count, "resource", "resources")} outside the request were not compared.";

    public static string Stack(RunVerificationDto verification)
    {
        ArgumentNullException.ThrowIfNull(verification);
        return verification.StackFound == false
            ? "Azure has no deployment stack of this request."
            : $"Deployment stack: {verification.StackProvisioningState ?? "state unknown"} · {verification.AppliedCount.ToString(CultureInfo.InvariantCulture)} applied · "
                + $"{verification.FailedCount.ToString(CultureInfo.InvariantCulture)} failed.";
    }

    public const string TemplateHashNotChecked = "Template hash not checked: the platform can't read it from the deployment yet.";

    private static string PropertyChange(PropertyChangeKind? kind) => kind switch
    {
        PropertyChangeKind.Create => "added",
        PropertyChangeKind.Delete => "removed",
        PropertyChangeKind.Array => "list changed",
        _ => "changed",
    };

    private static string Count(int count, string one, string many) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {(count == 1 ? one : many)}");
}
