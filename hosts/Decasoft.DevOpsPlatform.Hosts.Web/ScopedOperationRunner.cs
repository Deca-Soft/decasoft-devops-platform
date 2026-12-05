using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Common;
using Microsoft.AspNetCore.Components.Authorization;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

// One of the two allowed users of IServiceScopeFactory. Scoped, so it lives in the circuit and reads that circuit's
// AuthenticationStateProvider.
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
            await SignInAsync(scope.ServiceProvider, user, cancellationToken).ConfigureAwait(false);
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
            await SignInAsync(scope.ServiceProvider, user, cancellationToken).ConfigureAwait(false);
            var service = scope.ServiceProvider.GetRequiredService<TService>();
            await operation(service, cancellationToken).ConfigureAwait(false);
        }
    }

    // Checked on every operation, not only at revalidation, so no operation through this runner starts once the
    // session has expired or been signed out.
    private async Task<SignedInUser> GetSignedInUserAsync()
    {
        var state = await authentication.GetAuthenticationStateAsync().ConfigureAwait(false);
        return SignedInUser.FromPrincipal(state.User, time.GetUtcNow()) ?? throw SessionEnded();
    }

    private static async Task SignInAsync(IServiceProvider operationServices, SignedInUser user, CancellationToken cancellationToken)
    {
        var sessions = operationServices.GetRequiredService<UserSessions>();
        if (!await sessions.IsOpenAsync(user.UserId, user.SessionIssuedAtUtc, cancellationToken).ConfigureAwait(false))
        {
            throw SessionEnded();
        }

        operationServices.GetRequiredService<OperationUser>().SignIn(user);
    }

    private static DomainException SessionEnded() =>
        new(SessionEndedCode, DomainErrorKind.Forbidden, "The session has ended. Sign in again.");
}
