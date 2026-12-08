using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Previews;

/// <param name="ResourceId">As Azure returned it: untrusted text.</param>
public sealed record PreviewChangeDto(PreviewChangeKind Kind, string ResourceId);

public sealed record PreviewCountsDto(int Create, int Delete, int Deploy, int Ignore, int Modify, int NoChange, int Unsupported, int Unknown);

/// <param name="Status">
/// As a reader should take it: queued or running past <paramref name="ExpiresAtUtc"/> reads as not finished, with its reason in
/// <paramref name="FailureCode"/>.
/// </param>
/// <param name="Counts">Null unless the preview succeeded; like <paramref name="HasDelete"/>.</param>
/// <param name="Changes">
/// Up to <see cref="PreviewRun.MaxStoredChanges"/>, deletes first; <paramref name="ChangesOmitted"/> more were counted but not stored.
/// Ignored resources are only counted (<see cref="PreviewCountsDto.Ignore"/>), never listed.
/// </param>
/// <param name="AzureErrorCode">Azure's code only, never its message.</param>
public sealed record PreviewRunDto(
    int PreviewRunId,
    int ChangeRequestId,
    int VersionNumber,
    string BundleHash,
    PreviewRunStatus Status,
    DateTimeOffset QueuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    PreviewCountsDto? Counts,
    bool? HasDelete,
    int ChangesOmitted,
    IReadOnlyList<PreviewChangeDto> Changes,
    string? FailureCode,
    string? AzureErrorCode);

/// <param name="Status">Of the newest preview of the request's latest version, as <see cref="PreviewRunDto.Status"/> reads.</param>
public sealed record RequestPreviewStatusDto(int ChangeRequestId, int VersionNumber, PreviewRunStatus Status);

/// <summary>A run as stored; <see cref="ToDto"/> applies the timeout, which needs the time of the read.</summary>
internal sealed record PreviewRunRow(
    int PreviewRunId,
    int ChangeRequestId,
    int VersionNumber,
    string BundleHash,
    PreviewRunStatus Status,
    DateTimeOffset QueuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    PreviewCountsDto Counts,
    bool HasDelete,
    int ChangesOmitted,
    List<PreviewChangeDto> Changes,
    string? FailureCode,
    string? AzureErrorCode)
{
    public PreviewRunDto ToDto(DateTimeOffset nowUtc)
    {
        var status = PreviewRun.StatusAt(Status, ExpiresAtUtc, nowUtc);
        var succeeded = status == PreviewRunStatus.Succeeded;
        return new PreviewRunDto(
            PreviewRunId,
            ChangeRequestId,
            VersionNumber,
            BundleHash,
            status,
            QueuedAtUtc,
            ExpiresAtUtc,
            StartedAtUtc,
            FinishedAtUtc,
            succeeded ? Counts : null,
            succeeded ? HasDelete : null,
            ChangesOmitted,
            Changes,
            status == Status ? FailureCode : PreviewRun.NotFinishedReason(StartedAtUtc),
            AzureErrorCode);
    }
}

/// <summary>The request's facts a preview is checked against, and the one version it is for.</summary>
internal sealed record PreviewTarget(
    int ProjectId,
    int EnvironmentId,
    string StackName,
    int RequesterUserId,
    ChangeRequestStatus Status,
    PreviewTargetVersion? Version);

internal sealed record PreviewTargetVersion(string BundleHash, int AuthorUserId);

internal sealed record PreviewRunState(int PreviewRunId, PreviewRunStatus Status, DateTimeOffset ExpiresAtUtc);

internal sealed record PreviewRunLatest(int ChangeRequestId, int VersionNumber, PreviewRunStatus Status, DateTimeOffset ExpiresAtUtc);

internal sealed record PreviewRequestOwner(int ChangeRequestId, int RequesterUserId, int VersionCount);

// Property access and constructors only: the repository translates these to SQL.
internal static class PreviewRunProjections
{
    public static readonly Expression<Func<PreviewRun, PreviewRunRow>> Row = r =>
        new PreviewRunRow(
            r.Id,
            r.ChangeRequestId,
            r.VersionNumber,
            r.BundleHash,
            r.Status,
            r.QueuedAtUtc,
            r.ExpiresAtUtc,
            r.StartedAtUtc,
            r.FinishedAtUtc,
            new PreviewCountsDto(r.CreateCount, r.DeleteCount, r.DeployCount, r.IgnoreCount, r.ModifyCount, r.NoChangeCount, r.UnsupportedCount, r.UnknownCount),
            r.HasDelete,
            r.ChangesOmitted,
            r.Changes
                .OrderBy(c => c.Kind == PreviewChangeKind.Delete ? 0 : 1)
                .ThenBy(c => c.Id)
                .Take(PreviewRun.MaxStoredChanges)
                .Select(c => new PreviewChangeDto(c.Kind, c.ResourceId))
                .ToList(),
            r.FailureCode,
            r.AzureErrorCode);

    public static readonly Expression<Func<PreviewRun, PreviewRunState>> State = r => new PreviewRunState(r.Id, r.Status, r.ExpiresAtUtc);

    public static readonly Expression<Func<PreviewRun, PreviewRunLatest>> Latest = r => new PreviewRunLatest(r.ChangeRequestId, r.VersionNumber, r.Status, r.ExpiresAtUtc);

    public static readonly Expression<Func<ChangeRequest, PreviewRequestOwner>> Owner = r => new PreviewRequestOwner(r.Id, r.RequesterUserId, r.VersionCount);

    public static Expression<Func<ChangeRequest, PreviewTarget>> Target(int versionNumber) => r =>
        new PreviewTarget(
            r.ProjectId,
            r.EnvironmentId,
            r.StackName,
            r.RequesterUserId,
            r.Status,
            r.Versions.Where(v => v.Number == versionNumber).Select(v => new PreviewTargetVersion(v.BundleHash, v.AuthorUserId)).FirstOrDefault());
}
