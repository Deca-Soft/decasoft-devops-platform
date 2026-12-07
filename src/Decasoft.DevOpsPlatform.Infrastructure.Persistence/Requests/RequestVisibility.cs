using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Requests;

/// <summary>The one SQL form of a request scope, for every read that shows a request or something about one.</summary>
internal static class RequestVisibility
{
    public static IQueryable<ChangeRequest> Of(PlatformDbContext db, RequestScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var requests = db.Set<ChangeRequest>();
        var members = db.Set<ProjectMember>();
        return scope switch
        {
            { Kind: RequestScopeKind.All } => requests,
            { Kind: RequestScopeKind.Member, MemberObjectId: { } objectId } => requests.Where(r => members.Any(m => m.ProjectId == r.ProjectId && m.MemberObjectId == objectId)),
            _ => requests.Where(_ => false),
        };
    }
}
