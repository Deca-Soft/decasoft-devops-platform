using Decasoft.DevOpsPlatform.Application.Security;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

/// <summary>The guard with the Entra check off: the token's roles decide, as in Development.</summary>
internal sealed class TokenRoleGuard(IAuthorizer authorizer) : IActionGuard
{
    public Task DemandAsync(AppAction action, CancellationToken cancellationToken) =>
        authorizer.IsAllowed(action) ? Task.CompletedTask : Task.FromException(RoleAuthorizer.Forbidden());
}
