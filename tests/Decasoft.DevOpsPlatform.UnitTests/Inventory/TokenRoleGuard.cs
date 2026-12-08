using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

/// <summary>
/// The guard with the Entra check off: the token's roles decide, as in Development. A step-up verification is taken as done:
/// the tests that check it build the real guard (StepUpTests, ChangeRequestServiceTests.StepUp).
/// </summary>
internal sealed class TokenRoleGuard(ICurrentUser user) : IActionGuard
{
    public Task<IReadOnlyList<string>> DemandAsync(AppAction action, CancellationToken cancellationToken) =>
        new RoleAuthorizer(user).IsAllowed(action) ? Task.FromResult(user.Roles) : Task.FromException<IReadOnlyList<string>>(RoleAuthorizer.Forbidden());

    public Task<IReadOnlyList<string>> DemandAsync(AppAction action, StepUpSubject stepUp, CancellationToken cancellationToken) =>
        DemandAsync(action, cancellationToken);
}
