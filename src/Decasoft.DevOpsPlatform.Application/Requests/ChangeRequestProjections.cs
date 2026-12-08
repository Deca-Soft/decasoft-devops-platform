using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Requests;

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

    public static readonly Expression<Func<AuditEntry, CommandKeyUse>> KeyUse = a => new CommandKeyUse(a.Id, a.Action, a.ChangeRequestId, a.ActorUserId);

    public static readonly Expression<Func<ChangeRequest, ChangedRequest>> Changed = r => new ChangedRequest(r.Version, r.RequesterUserId);
}

public sealed record ChangedRequest(int Version, int RequesterUserId);

internal sealed record RequestFacts(int RequesterUserId);

internal sealed record CommandKeyUse(int AuditEntryId, string Action, int? ChangeRequestId, int? ActorUserId);

/// <param name="Number">Null when no version of the request has the key.</param>
internal sealed record VersionByKey(int? Number);
