using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Common;
using Microsoft.AspNetCore.Components.Authorization;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

// One of the two allowed users of IServiceScopeFactory. Scoped, so it lives in the circuit and reads that circuit's
// AuthenticationStateProvider, which revalidation keeps current.
internal sealed class ScopedOperationRunner(
    IServiceScopeFactory scopeFactory,
    AuthenticationStateProvider authentication,
    TimeProvider time) : IOperationRunner
{
    public const string SessionEndedCode = "auth.session_ended";

    public async Task<TResult> RunAsync<TService, TResult>(Func<TService, CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
        where TService : notnull
    {
        ArgumentNullException.ThrowIfNull(operation);

        var user = await GetSignedInUserAsync().ConfigureAwait(false);
        var scope = scopeFactory.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            scope.ServiceProvider.GetRequiredService<OperationUser>().SignIn(user);
            var service = scope.ServiceProvider.GetRequiredService<TService>();
            return await operation(service, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task RunAsync<TService>(Func<TService, CancellationToken, Task> operation, CancellationToken cancellationToken)
        where TService : notnull
    {
        ArgumentNullException.ThrowIfNull(operation);

        var user = await GetSignedInUserAsync().ConfigureAwait(false);
        var scope = scopeFactory.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            scope.ServiceProvider.GetRequiredService<OperationUser>().SignIn(user);
            var service = scope.ServiceProvider.GetRequiredService<TService>();
            await operation(service, cancellationToken).ConfigureAwait(false);
        }
    }

    // Checked on every operation, not only at revalidation, so nothing runs after the session's end.
    private async Task<SignedInUser> GetSignedInUserAsync()
    {
        var state = await authentication.GetAuthenticationStateAsync().ConfigureAwait(false);
        return SignedInUser.FromPrincipal(state.User, time.GetUtcNow())
            ?? throw new DomainException(SessionEndedCode, DomainErrorKind.Forbidden, "The session has ended. Sign in again.");
    }
}
