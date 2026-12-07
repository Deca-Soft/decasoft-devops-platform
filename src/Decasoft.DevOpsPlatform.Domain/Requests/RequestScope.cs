using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Requests;

/// <summary>Ordered from narrowest to widest: each kind sees everything the ones before it see.</summary>
public enum RequestScopeKind
{
    None = 0,

    /// <summary>The requests of the projects the person is a member of.</summary>
    Member = 1,

    /// <summary>Every request.</summary>
    All = 2,
}

/// <summary>
/// Which change requests a person may see and act on. The Application layer resolves it from the signed-in user;
/// repositories apply it in SQL. It never comes from the UI.
/// </summary>
public sealed record RequestScope
{
    public const string MemberRequiredCode = "change_requests.scope_member_required";

    private RequestScope(RequestScopeKind kind, Guid? memberObjectId)
    {
        Kind = kind;
        MemberObjectId = memberObjectId;
    }

    public static RequestScope None { get; } = new(RequestScopeKind.None, null);

    public static RequestScope All { get; } = new(RequestScopeKind.All, null);

    public RequestScopeKind Kind { get; }

    /// <summary>The Entra object ID whose memberships count; set for <see cref="RequestScopeKind.Member"/> only.</summary>
    public Guid? MemberObjectId { get; }

    public static RequestScope Member(Guid memberObjectId) =>
        memberObjectId == Guid.Empty
            ? throw new DomainException(MemberRequiredCode, DomainErrorKind.Validation, "A member scope needs the person's Entra object ID.")
            : new RequestScope(RequestScopeKind.Member, memberObjectId);

    public RequestScope Union(RequestScope other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (Kind == RequestScopeKind.Member && other.Kind == RequestScopeKind.Member && MemberObjectId != other.MemberObjectId)
        {
            throw new ArgumentException("Two people's member scopes can't be joined into one scope.", nameof(other));
        }

        return other.Kind > Kind ? other : this;
    }
}
