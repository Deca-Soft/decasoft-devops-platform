namespace Decasoft.DevOpsPlatform.Application.Security;

/// <summary>What a service may be asked to do on behalf of the current user; each one needs a row in the authorizer's table.</summary>
public enum AppAction
{
    ReadInventory = 1,
    RequestInventoryScan = 2,
    ApproveInventoryRemoval = 3,
}

/// <summary>Decides for the operation's current user. Deny by default: an action with no row, or a user with no listed role, is refused.</summary>
public interface IAuthorizer
{
    bool IsAllowed(AppAction action);

    /// <exception cref="Domain.Common.DomainException">Kind Forbidden, code <see cref="AuthErrorCodes.Forbidden"/>, when not allowed.</exception>
    void Demand(AppAction action);
}
