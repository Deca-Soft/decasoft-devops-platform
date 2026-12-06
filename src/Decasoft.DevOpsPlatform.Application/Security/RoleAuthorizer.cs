using System.Collections.Frozen;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Application.Security;

/// <summary>The roles each action needs: holding any one of them is enough.</summary>
public static class AuthorizationTable
{
    public static FrozenDictionary<AppAction, FrozenSet<string>> Rows { get; } = new Dictionary<AppAction, FrozenSet<string>>
    {
        [AppAction.ReadInventory] = AppRoles.All.ToFrozenSet(StringComparer.Ordinal),
        [AppAction.RequestInventoryScan] = new[] { AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),
        [AppAction.ApproveInventoryRemoval] = new[] { AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),
    }.ToFrozenDictionary();
}

public sealed class RoleAuthorizer : IAuthorizer
{
    private readonly ICurrentUser _user;
    private readonly IReadOnlyDictionary<AppAction, FrozenSet<string>> _rows;

    public RoleAuthorizer(ICurrentUser user)
        : this(user, AuthorizationTable.Rows)
    {
    }

    internal RoleAuthorizer(ICurrentUser user, IReadOnlyDictionary<AppAction, FrozenSet<string>> rows)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(rows);
        _user = user;
        _rows = rows;
    }

    public bool IsAllowed(AppAction action) =>
        _rows.TryGetValue(action, out var roles) && _user.Roles.Any(roles.Contains);

    public void Demand(AppAction action)
    {
        if (!IsAllowed(action))
        {
            throw new DomainException(AuthErrorCodes.Forbidden, DomainErrorKind.Forbidden, "The current user's roles do not allow this action.");
        }
    }
}
