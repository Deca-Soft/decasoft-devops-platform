using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Requests;

public sealed record ChangeRequestSummaryDto(
    int ChangeRequestId,
    int Version,
    int ProjectId,
    int EnvironmentId,
    string StackName,
    ChangeRequestStatus Status,
    int RequesterUserId,
    int VersionCount,
    DateTimeOffset CreatedAtUtc);

public sealed record ChangeRequestParameterDto(string Name, ParameterProvenance Provenance);

public sealed record ChangeRequestVersionDto(
    int Number, string BundleHash, int AuthorUserId, DateTimeOffset CreatedAtUtc, DateTimeOffset? SupersededAtUtc, IReadOnlyList<ChangeRequestParameterDto> Parameters);

public sealed record ChangeRequestDecisionDto(int VersionNumber, ChangeRequestOutcome Outcome, int ApproverUserId, string BundleHash, DateTimeOffset DecidedAtUtc);

public sealed record ChangeRequestDetailDto(ChangeRequestSummaryDto Summary, IReadOnlyList<ChangeRequestVersionDto> Versions, IReadOnlyList<ChangeRequestDecisionDto> Decisions);

// Property access and constructors only: the repository translates these to SQL.
internal static class ChangeRequestProjections
{
    public static readonly Expression<Func<ChangeRequest, ChangeRequestSummaryDto>> Summary = r =>
        new ChangeRequestSummaryDto(r.Id, r.Version, r.ProjectId, r.EnvironmentId, r.StackName, r.Status, r.RequesterUserId, r.VersionCount, r.CreatedAtUtc);

    public static readonly Expression<Func<ChangeRequest, ChangeRequestDetailDto>> Detail = r =>
        new ChangeRequestDetailDto(
            new ChangeRequestSummaryDto(r.Id, r.Version, r.ProjectId, r.EnvironmentId, r.StackName, r.Status, r.RequesterUserId, r.VersionCount, r.CreatedAtUtc),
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
                .Select(d => new ChangeRequestDecisionDto(d.VersionNumber, d.Outcome, d.ApproverUserId, d.BundleHash, d.DecidedAtUtc))
                .ToList());
}
