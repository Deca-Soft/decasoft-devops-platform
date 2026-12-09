using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <param name="Origin">A request made on the form had no AI check; its approver is told so.</param>
/// <param name="AwaitingSecondApproval">The latest version has one production approval and waits for a second approver.</param>
public sealed record ChangeRequestSummaryDto(
    int ChangeRequestId,
    int Version,
    int ProjectId,
    int EnvironmentId,
    string StackName,
    ChangeRequestStatus Status,
    int RequesterUserId,
    int VersionCount,
    DateTimeOffset CreatedAtUtc,
    ChangeRequestOrigin Origin,
    bool AwaitingSecondApproval);

/// <param name="UserId">The reader: a list of their own requests reads again for a request it doesn't list only when its event names them.</param>
/// <param name="MoreThanListed">The list reached <see cref="ChangeRequest.ListMaxCount"/>.</param>
public sealed record ChangeRequestListDto(int UserId, IReadOnlyList<ChangeRequestSummaryDto> Requests, bool MoreThanListed);

/// <summary>The failed requests a reader may recover: a list of its own, beside the approved ones to run.</summary>
public sealed record FailedRequestListDto(IReadOnlyList<ChangeRequestSummaryDto> Requests, bool MoreThanListed);

public sealed record ChangeRequestParameterDto(string Name, ParameterProvenance Provenance);

public sealed record ChangeRequestVersionDto(
    int Number, string BundleHash, int AuthorUserId, DateTimeOffset CreatedAtUtc, DateTimeOffset? SupersededAtUtc, IReadOnlyList<ChangeRequestParameterDto> Parameters);

/// <param name="ProductionRuleApplied">The environment was production at the decision; null on decisions made before DOP-100.</param>
public sealed record ChangeRequestDecisionDto(
    int VersionNumber, ChangeRequestOutcome Outcome, int ApproverUserId, string BundleHash, DateTimeOffset DecidedAtUtc, bool? ProductionRuleApplied);

public sealed record ChangeRequestDetailDto(ChangeRequestSummaryDto Summary, IReadOnlyList<ChangeRequestVersionDto> Versions, IReadOnlyList<ChangeRequestDecisionDto> Decisions);

/// <param name="ChangedAtUtc">When the request last changed: in the Execution page's statuses, its last status change.</param>
public sealed record ExecutionItemDto(ChangeRequestSummaryDto Request, DateTimeOffset ChangedAtUtc);

/// <param name="MoreThanListed">The group reached <see cref="ChangeRequest.ListMaxCount"/>: it lists the latest changed.</param>
public sealed record ExecutionGroupDto(ChangeRequestStatus Status, IReadOnlyList<ExecutionItemDto> Requests, bool MoreThanListed);

/// <param name="Groups">One per status of <see cref="ChangeRequestRuns.ExecutionStatuses"/>, in that order, empty ones included.</param>
public sealed record ExecutionListDto(IReadOnlyList<ExecutionGroupDto> Groups);

/// <param name="MarkedBy">Null while the attempt a Retry added waits to be marked as run.</param>
/// <param name="Verification">The attempt's newest check as a reader should take it; null when nothing checked it.</param>
/// <param name="Waiting">Not marked as run yet, on the current version of a request still approved: an attempt that can still be marked.</param>
/// <param name="Kind">By hand or by the platform; null while the attempt is not run.</param>
public sealed record RunHistoryEntryDto(
    int VersionNumber, int Attempt, DateTimeOffset? MarkedAtUtc, RequestActor? MarkedBy, VerificationStatus? Verification, bool Waiting = false, ChangeRequestRunKind? Kind = null);

/// <param name="Runs">Every attempt of every version, the latest first.</param>
/// <param name="MoreThanListed">The request has more than <see cref="ChangeRequest.ListMaxCount"/> attempts: the latest are listed.</param>
public sealed record RequestRunHistoryDto(IReadOnlyList<RunHistoryEntryDto> Runs, bool MoreThanListed);

// Property access and constructors only: the repository translates these to SQL.
internal static class ChangeRequestProjections
{
    public static readonly Expression<Func<ChangeRequest, ChangeRequestSummaryDto>> Summary = r =>
        new ChangeRequestSummaryDto(
            r.Id, r.Version, r.ProjectId, r.EnvironmentId, r.StackName, r.Status, r.RequesterUserId, r.VersionCount, r.CreatedAtUtc, r.Origin, r.FirstApproverUserId != null);

    public static readonly Expression<Func<ChangeRequest, ChangeRequestDetailDto>> Detail = r =>
        new ChangeRequestDetailDto(
            new ChangeRequestSummaryDto(
                r.Id, r.Version, r.ProjectId, r.EnvironmentId, r.StackName, r.Status, r.RequesterUserId, r.VersionCount, r.CreatedAtUtc, r.Origin, r.FirstApproverUserId != null),
            r.Versions
                .OrderBy(v => v.Number)
                .Take(ChangeRequest.MaxVersions)
                .Select(v => new ChangeRequestVersionDto(
                    v.Number,
                    v.BundleHash,
                    v.AuthorUserId,
                    v.CreatedAtUtc,
                    v.SupersededAtUtc,
                    v.Parameters.OrderBy(p => p.Name).Take(ChangeRequestParameter.MaxCount).Select(p => new ChangeRequestParameterDto(p.Name, p.Provenance)).ToList()))
                .ToList(),
            r.Decisions
                .OrderBy(d => d.Id)
                .Take(ChangeRequest.MaxDecisions)
                .Select(d => new ChangeRequestDecisionDto(d.VersionNumber, d.Outcome, d.ApproverUserId, d.BundleHash, d.DecidedAtUtc, d.ProductionRuleApplied))
                .ToList());

    /// <summary>What a command checks before it loads the request to change it.</summary>
    public static readonly Expression<Func<ChangeRequest, RequestFacts>> Facts = r => new RequestFacts(r.RequesterUserId);

    public static Expression<Func<ChangeRequest, VersionByKey>> VersionWithKey(Guid creationKey) => r =>
        new VersionByKey(r.Versions.Where(v => v.CreationKey == creationKey).Select(v => (int?)v.Number).FirstOrDefault());

    public static readonly Expression<Func<ChangeRequest, ChangedRequest>> Changed = r => new ChangedRequest(r.Version, r.RequesterUserId);

    public static readonly Expression<Func<ChangeRequest, ExecutionItemDto>> ExecutionItem = r =>
        new ExecutionItemDto(
            new ChangeRequestSummaryDto(
                r.Id, r.Version, r.ProjectId, r.EnvironmentId, r.StackName, r.Status, r.RequesterUserId, r.VersionCount, r.CreatedAtUtc, r.Origin, r.FirstApproverUserId != null),
            r.ModifiedAtUtc ?? r.CreatedAtUtc);

    /// <summary>The latest attempts first, one more than are listed.</summary>
    public static readonly Expression<Func<ChangeRequest, RunRows>> Runs = r =>
        new RunRows(r.Runs
            .OrderByDescending(run => run.VersionNumber)
            .ThenByDescending(run => run.Attempt)
            .Take(ChangeRequest.ListMaxCount + 1)
            .Select(run => new RunRow(run.VersionNumber, run.Attempt, run.MarkedByUserId, run.MarkedAtUtc, run.Kind))
            .ToList());

    public static readonly Expression<Func<RunVerification, RunCheckRow>> RunCheck = v => new RunCheckRow(v.VersionNumber, v.Attempt, v.Status, v.ExpiresAtUtc);
}

public sealed record ChangedRequest(int Version, int RequesterUserId);

internal sealed record RunRow(int VersionNumber, int Attempt, int? MarkedByUserId, DateTimeOffset? MarkedAtUtc, ChangeRequestRunKind? Kind);

internal sealed record RunRows(List<RunRow> Runs);

/// <param name="Status">As stored: a check queued or running past <paramref name="ExpiresAtUtc"/> reads as not finished.</param>
internal sealed record RunCheckRow(int VersionNumber, int Attempt, VerificationStatus Status, DateTimeOffset ExpiresAtUtc);

internal sealed record RequestFacts(int RequesterUserId);

/// <param name="Number">Null when no version of the request has the key.</param>
internal sealed record VersionByKey(int? Number);
