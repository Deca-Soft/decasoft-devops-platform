using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Users;

namespace Decasoft.DevOpsPlatform.Application.Users;

public static class SignInRoles
{
    private static readonly Dictionary<string, UserRoles> Flags = new(StringComparer.Ordinal)
    {
        [AppRoles.Requester] = UserRoles.Requester,
        [AppRoles.Approver] = UserRoles.Approver,
        [AppRoles.BackupApprover] = UserRoles.BackupApprover,
        [AppRoles.Viewer] = UserRoles.Viewer,
        [AppRoles.Admin] = UserRoles.Admin,
    };

    /// <summary>The roles that decide on requests: the authorization table's row for approving, which a unit test holds these to.</summary>
    public static UserRoles Deciding => UserRoles.Approver | UserRoles.BackupApprover | UserRoles.Admin;

    /// <summary>Values that are no app role are left out, as the authorizer ignores them.</summary>
    public static UserRoles From(IEnumerable<string> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        return roles.Aggregate(UserRoles.None, (all, role) => all | Flags.GetValueOrDefault(role));
    }

    public static bool Decides(IEnumerable<string> roles) => (From(roles) & Deciding) != UserRoles.None;
}
