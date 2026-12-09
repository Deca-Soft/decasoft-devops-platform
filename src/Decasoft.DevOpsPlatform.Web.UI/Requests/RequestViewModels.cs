using System.Buffers;
using System.Globalization;
using System.Text;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

/// <param name="NeedsAttention">Waiting on someone: the warning badge with only its icon red (docs/17 "UI component library").</param>
public sealed record RequestBadge(string Text, BadgeColor Color, bool NeedsAttention);

public sealed record PreviewNote(string Text, string TestId);

/// <summary>A request in a list: what the list and inbox show, every name already looked up.</summary>
/// <param name="IsProduction">Null when the environment couldn't be read: the list then claims neither.</param>
/// <param name="ChangedAtUtc">The time a list ordered by last change shows instead of the creation time.</param>
public sealed record RequestListItem(
    int ChangeRequestId, string Code, string Title, string Where, int VersionCount, RequestBadge Status, bool? IsProduction, DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ChangedAtUtc = null);

/// <summary>The names a list needs: a request's project and environment by id, and its blueprint's title.</summary>
public sealed class RequestNames
{
    private readonly Dictionary<int, NamedEnvironmentDto> environments;
    private readonly IReadOnlyList<BlueprintDto> blueprints;

    public RequestNames(RequestListNamesDto names)
    {
        ArgumentNullException.ThrowIfNull(names);
        environments = names.Environments.ToDictionary(e => e.EnvironmentId);
        blueprints = names.Blueprints;
    }

    /// <summary>The environments a list's requests name, each once, for <see cref="ChangeRequestViews.GetListNamesAsync"/>.</summary>
    public static IReadOnlyCollection<int> EnvironmentIdsOf(ChangeRequestListDto list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return [.. list.Requests.Select(r => r.EnvironmentId).Distinct()];
    }

    public RequestListItem Item(ChangeRequestSummaryDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (projectKey, blueprintKey, instance) = RequestStacks.Parts(request.StackName);
        var title = RequestText.Title(blueprints.FirstOrDefault(b => b.Key == blueprintKey)?.Title, instance, request.StackName);
        var environment = environments.GetValueOrDefault(request.EnvironmentId);
        var where = environment is null ? $"{projectKey} · environment unavailable" : $"{environment.ProjectName} · {environment.Name}";
        return new RequestListItem(
            request.ChangeRequestId,
            RequestText.Code(request.ChangeRequestId),
            title,
            where,
            request.VersionCount,
            RequestText.Status(request.Status, request.AwaitingSecondApproval),
            environment?.IsProduction,
            request.CreatedAtUtc);
    }
}

public static class RequestText
{
    public static string Code(int changeRequestId) => string.Create(CultureInfo.InvariantCulture, $"CR-{changeRequestId}");

    public static string Href(int changeRequestId) => string.Create(CultureInfo.InvariantCulture, $"/requests/{changeRequestId}");

    public static string Version(int number) => string.Create(CultureInfo.InvariantCulture, $"v{number}");

    public static string Title(string? blueprintTitle, string instance, string stackName) =>
        blueprintTitle is null || instance.Length == 0 ? stackName : $"{blueprintTitle} {instance}";

    /// <summary>
    /// Azure text with its invisible and direction characters written out as [U+XXXX]: rendered as text it can still reorder
    /// or hide what a reader sees, and an approver must see the ID as Azure sent it.
    /// </summary>
    public static string Visible(string untrusted)
    {
        ArgumentNullException.ThrowIfNull(untrusted);
        var visible = new StringBuilder(untrusted.Length + 16);
        var hiddenFound = false;
        var rest = untrusted.AsSpan();
        while (!rest.IsEmpty)
        {
            // By code point, so the tag characters and the musical formatting marks above U+FFFF are seen; a lone surrogate
            // is no code point at all and is written out as the unit it is.
            if (Rune.DecodeFromUtf16(rest, out var rune, out var consumed) != OperationStatus.Done)
            {
                visible.Append(CultureInfo.InvariantCulture, $"[U+{(int)rest[0]:X4}]");
                hiddenFound = true;
                rest = rest[1..];
                continue;
            }

            if (IsHidden(rune))
            {
                visible.Append(CultureInfo.InvariantCulture, $"[U+{rune.Value:X4}]");
                hiddenFound = true;
            }
            else
            {
                visible.Append(rest[..consumed]);
            }

            rest = rest[consumed..];
        }

        return hiddenFound ? visible.ToString() : untrusted;
    }

    private static bool IsHidden(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format or UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    public static RequestBadge Status(ChangeRequestStatus status, bool awaitingSecondApproval) => status switch
    {
        ChangeRequestStatus.Draft => new("Draft", BadgeColor.Informative, NeedsAttention: false),
        ChangeRequestStatus.Submitted when awaitingSecondApproval => new("1 of 2 approvals", BadgeColor.Warning, NeedsAttention: true),
        ChangeRequestStatus.Submitted => new("Awaiting approval", BadgeColor.Warning, NeedsAttention: true),
        ChangeRequestStatus.Approved => new("Approved", BadgeColor.Success, NeedsAttention: false),
        ChangeRequestStatus.Rejected => new("Rejected", BadgeColor.Danger, NeedsAttention: false),
        ChangeRequestStatus.Cancelled => new("Cancelled", BadgeColor.Informative, NeedsAttention: false),
        ChangeRequestStatus.Run => new("Run", BadgeColor.Informative, NeedsAttention: false),
        ChangeRequestStatus.Verified => new("Verified", BadgeColor.Success, NeedsAttention: false),
        ChangeRequestStatus.Failed => new("Failed", BadgeColor.Danger, NeedsAttention: false),
        _ => new(status.ToString(), BadgeColor.Informative, NeedsAttention: false),
    };

    /// <summary>A draft as the Home page lists it to its requester, who is the one it waits for.</summary>
    public static RequestBadge Draft(PreviewRunStatus? latestPreview) => latestPreview switch
    {
        PreviewRunStatus.Failed => new("Preview failed", BadgeColor.Danger, NeedsAttention: false),
        PreviewRunStatus.NotFinished => new("Preview didn't finish", BadgeColor.Warning, NeedsAttention: true),
        _ => new("Not submitted", BadgeColor.Informative, NeedsAttention: false),
    };

    public static string Kind(EnvironmentKind kind) => kind switch
    {
        EnvironmentKind.Dev => "Development",
        EnvironmentKind.Test => "Test",
        EnvironmentKind.Prod => "Production",
        _ => "Other",
    };

    public static RequestBadge Change(PreviewChangeKind kind) => kind switch
    {
        PreviewChangeKind.Create => new("Create", BadgeColor.Success, NeedsAttention: false),
        PreviewChangeKind.Modify => new("Modify", BadgeColor.Warning, NeedsAttention: true),
        PreviewChangeKind.Delete => new("Delete", BadgeColor.Danger, NeedsAttention: false),
        PreviewChangeKind.Deploy => new("Deploy", BadgeColor.Informative, NeedsAttention: false),
        PreviewChangeKind.NoChange => new("No change", BadgeColor.Informative, NeedsAttention: false),
        PreviewChangeKind.Ignore => new("Ignored", BadgeColor.Informative, NeedsAttention: false),
        PreviewChangeKind.Unsupported => new("Unsupported", BadgeColor.Informative, NeedsAttention: false),
        _ => new("Unknown", BadgeColor.Informative, NeedsAttention: false),
    };

    public static string PreviewFailure(string? failureCode, string? azureErrorCode) => failureCode switch
    {
        PreviewFailureCodes.AzureError when AzureRefusalText.IsMissingPermission(azureErrorCode) => AzureRefusalText.Sentence(azureErrorCode!),
        PreviewFailureCodes.AzureError when AzureErrorCodes.IsNameTaken(azureErrorCode) =>
            "This name is already in use in Azure: the names of this kind of resource are unique across Azure. A request keeps its name, so cancel this request and start a new one with a different name.",
        PreviewFailureCodes.AzureError when azureErrorCode is not null => $"Azure refused the preview ({azureErrorCode}). Change the parameters and preview again.",
        PreviewFailureCodes.AzureError => "Azure refused the preview. Change the parameters and preview again.",
        PreviewFailureCodes.IdentityUnavailable => "The preview couldn't sign in to Azure. Try again later; an Admin may need to check the preview identity.",
        PreviewFailureCodes.TimedOut => "The preview took too long and stopped. Preview again.",
        PreviewFailureCodes.BundleChanged => "The deployment changed since this version was made. Save a new version and preview it.",
        _ when failureCode is not null && DomainErrorTranslator.Describe(failureCode) is { } known => known,
        _ => "The preview failed. Preview again in a moment.",
    };

    public static string PreviewNotFinished(int versionNumber, string? reason) => reason == PreviewNotFinishedReasons.NotStarted
        ? $"The preview of {Version(versionNumber)} didn't start before it expired, so nothing was checked."
        : $"The preview of {Version(versionNumber)} was stopped before it finished, so nothing was checked.";

    /// <summary>The notes under a succeeded preview's list: "no change" only when Azure counted nothing else and nothing was left out.</summary>
    public static IReadOnlyList<PreviewNote> PreviewNotes(PreviewRunDto preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        List<PreviewNote> notes = [];
        if (preview is { ChangesOmitted: 0, Counts: { Create: 0, Delete: 0, Deploy: 0, Ignore: 0, Modify: 0, Unsupported: 0, Unknown: 0 } })
        {
            notes.Add(new("Azure predicts no change to any resource.", TestIds.RequestPreviewNoChange));
        }

        // Omitted entries can be NoChange ones, which the counts strip calls "no change": they are resources, not changes.
        if (NotListed(preview.ChangesOmitted, preview.Changes.Count) is { } notListed)
        {
            notes.Add(new(notListed, TestIds.RequestPreviewNotListed));
        }

        // Ignore is every other resource of the group under incremental what-if, and also the template's own resources past what-if's limits for expanding nested templates.
        if (preview.Counts is { Ignore: > 0 and var ignored })
        {
            notes.Add(new(ignored == 1 ? "Azure did not compare 1 resource (marked Ignore)." : string.Create(CultureInfo.InvariantCulture, $"Azure did not compare {ignored} resources (marked Ignore)."), TestIds.RequestPreviewNotCompared));
        }

        return notes;
    }

    private static string? NotListed(int omitted, int listed) => (omitted, listed) switch
    {
        (0, _) => null,
        (1, 0) => "Azure counted 1 resource, but it can't be listed: its resource ID was missing or too long.",
        (_, 0) => string.Create(CultureInfo.InvariantCulture, $"Azure counted {omitted} resources, but none can be listed: their resource IDs were missing or too long."),
        (1, _) => "1 more resource was counted but isn't listed.",
        _ => string.Create(CultureInfo.InvariantCulture, $"{omitted} more resources were counted but aren't listed."),
    };

    public static string History(RequestHistoryEntryDto entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var version = entry.VersionNumber is { } number ? $" version {number.ToString(CultureInfo.InvariantCulture)}" : string.Empty;
        var who = Actor(entry);
        return entry.Action switch
        {
            AuditEntry.ChangeRequestCreated => $"{who} created the request",
            AuditEntry.ChangeRequestVersionAdded => $"{who} saved{version}",
            AuditEntry.ChangeRequestPreviewQueued => $"{who} asked for a preview of{version}",
            AuditEntry.ChangeRequestSubmitted => $"{who} submitted{version} for approval",
            AuditEntry.ChangeRequestApproved => $"{who} approved{version}",
            AuditEntry.ChangeRequestRejected => $"{who} rejected{version}",
            AuditEntry.ChangeRequestCancelled => $"{who} cancelled the request",
            AuditEntry.ChangeRequestScriptDownloaded => $"{who} downloaded the scripts of{version}",
            AuditEntry.ChangeRequestMarkedRun => $"{who} marked{version} as run",
            AuditEntry.ChangeRequestRunStarted => $"{who} started a platform run of{version}",
            AuditEntry.ChangeRequestRunFinished => PlatformRunText.HistoryEnd(entry.OutcomeCode, version),
            AuditEntry.ChangeRequestVerified => "The verification found no difference: the run is verified",
            AuditEntry.ChangeRequestFailed => "The verification found differences: the run failed",
            AuditEntry.ChangeRequestVerificationQueued => $"{who} asked to verify the run again",
            AuditEntry.ChangeRequestRetried => $"{who} retried{version}: it is approved again as a new attempt",
            _ => $"{who} changed the request",
        };
    }

    private static string Actor(RequestHistoryEntryDto entry) => entry.Actor switch
    {
        RequestActor.You => "You",
        RequestActor.Requester => "The requester",
        _ => entry.Action switch
        {
            AuditEntry.ChangeRequestApproved or AuditEntry.ChangeRequestRejected or AuditEntry.ChangeRequestMarkedRun or AuditEntry.ChangeRequestVerificationQueued
                or AuditEntry.ChangeRequestRetried => "An approver",
            AuditEntry.ChangeRequestCancelled or AuditEntry.ChangeRequestRunStarted or AuditEntry.ChangeRequestRunFinished => "An Admin",
            _ => "Someone else",
        },
    };
}
