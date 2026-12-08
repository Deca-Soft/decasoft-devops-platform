using System.Globalization;
using Decasoft.DevOpsPlatform.Application.Verifications;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

/// <summary>What the run panel says about a verification after a run (DOP-191). Azure's text never reaches it: only codes and IDs.</summary>
public static class RunVerificationText
{
    public static string Headline(RunVerificationDto verification)
    {
        ArgumentNullException.ThrowIfNull(verification);
        var version = RequestText.Version(verification.VersionNumber);
        return verification.Status switch
        {
            VerificationStatus.Queued => $"The check of the run of {version} is waiting to start.",
            VerificationStatus.Running => $"Checking Azure against what {version} deploys.",
            VerificationStatus.Verified => $"Verified: Azure holds what {version} deploys.",
            VerificationStatus.Differences => $"Failed: {Count(verification.DifferenceCount, "resource differs", "resources differ")} from what {version} deploys.",
            VerificationStatus.NotFinished when verification.FailureCode == VerificationNotFinishedReasons.NotStarted =>
                $"The check of the run of {version} didn't start before it expired, so nothing was checked. Verify again to check it.",
            VerificationStatus.NotFinished => $"The check of the run of {version} was stopped before it finished, so nothing was checked. Verify again to check it.",
            _ => $"The run of {version} couldn't be checked: {Reason(verification)} Nothing was marked failed.",
        };
    }

    public static string Reason(RunVerificationDto verification)
    {
        ArgumentNullException.ThrowIfNull(verification);
        return verification.FailureCode switch
        {
            VerificationFailureCodes.AzureError => verification.AzureErrorCode is { } code ? $"Azure refused the check ({code})." : "Azure refused the check.",
            VerificationFailureCodes.IdentityUnavailable => "the platform couldn't sign in to Azure. An Admin may need to check the preview identity.",
            VerificationFailureCodes.TimedOut => "Azure took too long to answer.",
            VerificationFailureCodes.BundleChanged or VerificationFailureCodes.DeploymentUnavailable => "the approved deployment can't be rebuilt to compare with.",
            VerificationFailureCodes.NotComparable => $"Azure couldn't compare {Count(verification.NotComparableCount, "resource", "resources")} of the template.",
            _ => "the check stopped with an error.",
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
