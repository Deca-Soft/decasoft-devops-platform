namespace Decasoft.DevOpsPlatform.Application.Security;

/// <summary>What a service may be asked to do on behalf of the current user; each one needs a row in the authorizer's table.</summary>
public enum AppAction
{
    ReadInventory = 1,
    RequestInventoryScan = 2,
}

/// <summary>Decides for the operation's current user. Deny by default: an action with no row, or a user with no listed role, is refused.</summary>
public interface IAuthorizer
{
    bool IsAllowed(AppAction action);

    /// <exception cref="Domain.Common.DomainException">Kind Forbidden, code <see cref="AuthErrorCodes.Forbidden"/>, when not allowed.</exception>
    /// <exception cref="InvalidOperationException">An allowed write action: those go through <see cref="IActionGuard.DemandAsync"/>.</exception>
    void Demand(AppAction action);
}

/// <summary>
/// The only way to demand a write action: the token's roles first, then Entra ID is asked whether the account still exists,
/// is enabled and holds a role the action needs. Reads never reach Entra ID.
/// </summary>
public interface IActionGuard
{
    /// <exception cref="Domain.Common.DomainException">
    /// <see cref="AuthErrorCodes.Forbidden"/> when the token's roles don't allow it; <see cref="AuthErrorCodes.AccountRevoked"/>
    /// (Forbidden, every session of the user ended) when Entra ID no longer does; <see cref="AuthErrorCodes.AccountUnverified"/>
    /// (Conflict) when Entra ID couldn't be asked.
    /// </exception>
    Task DemandAsync(AppAction action, CancellationToken cancellationToken);
}
