using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

/// <summary>
/// What the run panel and the history say about a platform run (DOP-170): in progress, and how it ended, in plain words. Azure's
/// text never reaches it: only its error code.
/// </summary>
public static class PlatformRunText
{
    public static bool IsOpen(PlatformRunDto run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return PlatformRun.Expiry.IsOpen(run.Status);
    }

    public static string Progress(PlatformRunDto run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var version = RequestText.Version(run.VersionNumber);
        return run switch
        {
            { Status: PlatformRunStatus.Queued } => $"The platform's run of {version} is queued. This page shows Azure's answer when it comes.",
            { DeploymentSent: false } => $"The platform is sending {version} to Azure. This page shows Azure's answer when it comes.",
            _ => $"Azure is deploying {version}. This page shows Azure's answer when it comes.",
        };
    }

    /// <summary>How the run ended, for the panel; Azure's code only when Azure gave one.</summary>
    public static string Ended(PlatformRunDto run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var version = RequestText.Version(run.VersionNumber);
        var code = run.AzureErrorCode is { } azure ? $" ({azure})" : string.Empty;
        return run.Outcome switch
        {
            PlatformRunCodes.Succeeded => $"Azure finished deploying {version}. The check after the run compares Azure with what was approved.",
            PlatformRunCodes.DeploymentFailed => $"The deployment of {version} failed in Azure{code}. Retry runs the same version again; Fix as new version changes it.",
            PlatformRunCodes.AzureRefused => $"Azure refused the deployment of {version} before changing anything{code}, so the request is approved again. "
                + "Run it, or run the scripts yourself and mark it as run, once the cause is fixed.",
            PlatformRunCodes.IdentityUnavailable => "The platform's deployment identity couldn't sign in, so nothing reached Azure and the request is approved again. "
                + "An Admin checks the platform's Azure setup.",
            PlatformRunCodes.BundleChanged => $"What would run no longer matched the approved bundle of {version}, so nothing reached Azure and the request is approved "
                + "again. The requester saves a new version, which is previewed and approved again.",
            PlatformRunCodes.NotStarted => $"The platform's run of {version} didn't start before it expired, so nothing reached Azure and the request is approved again.",
            _ => $"The platform stopped following the deployment of {version} before Azure finished it, so its result isn't known yet. The check after the run settles it.",
        };
    }

    public static MessageBarIntent IntentOf(PlatformRunDto run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return run.Outcome switch
        {
            PlatformRunCodes.Succeeded => MessageBarIntent.Success,
            PlatformRunCodes.NotStarted or PlatformRunCodes.ResultUnknown => MessageBarIntent.Warning,
            _ => MessageBarIntent.Error,
        };
    }

    /// <summary>
    /// Whether the panel shows how the run ended: only while the request is where that end left it, for its version. A later run by
    /// hand of the same version, or a new version, has its own line.
    /// </summary>
    public static bool ShowsEnd(PlatformRunDto run, ChangeRequestStatus status, int versionCount)
    {
        ArgumentNullException.ThrowIfNull(run);
        return run.Outcome is { } outcome && run.VersionNumber == versionCount && status switch
        {
            ChangeRequestStatus.Approved => PlatformRunCodes.LeftAzureUnchanged(outcome),
            ChangeRequestStatus.Failed => outcome == PlatformRunCodes.DeploymentFailed,
            ChangeRequestStatus.Run => outcome is PlatformRunCodes.Succeeded or PlatformRunCodes.ResultUnknown,
            _ => false,
        };
    }

    /// <summary>The history's line for a <c>run_finished</c> entry.</summary>
    public static string HistoryEnd(string? outcomeCode, string version) => outcomeCode switch
    {
        PlatformRunCodes.Succeeded => $"Azure finished the platform's deployment of{version}",
        PlatformRunCodes.DeploymentFailed => $"The platform's deployment of{version} failed in Azure",
        PlatformRunCodes.AzureRefused => $"Azure refused the platform's deployment of{version} before changing anything; the request is approved again",
        PlatformRunCodes.IdentityUnavailable => "The platform's deployment identity couldn't sign in, so nothing reached Azure; the request is approved again",
        PlatformRunCodes.BundleChanged => $"The platform didn't deploy{version}: it no longer matched the approved bundle; the request is approved again",
        PlatformRunCodes.NotStarted => $"The platform's run of{version} didn't start before it expired; the request is approved again",
        PlatformRunCodes.ResultUnknown => $"The platform stopped following the deployment of{version}; the check after the run settles it",
        _ => $"The platform's run of{version} ended",
    };
}
