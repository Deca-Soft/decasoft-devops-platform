using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Users;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

// A circuit keeps the claims it opened with; at each interval this signs it out if the session has expired or the
// user signed out since it began (https://learn.microsoft.com/aspnet/core/blazor/security/#server-side-blazor-authentication).
// The sign-out check reads the database, so it runs in a scope of its own through the background runner.
internal sealed class SessionAuthenticationStateProvider(
    ILoggerFactory loggerFactory,
    IOptions<SignInSessionOptions> options,
    IBackgroundOperationRunner runner,
    TimeProvider time) : RevalidatingServerAuthenticationStateProvider(loggerFactory)
{
    protected override TimeSpan RevalidationInterval => options.Value.RevalidationInterval;

    protected override async Task<bool> ValidateAuthenticationStateAsync(AuthenticationState authenticationState, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authenticationState);

        return SignedInUser.FromPrincipal(authenticationState.User, time.GetUtcNow()) is { } user
            && await runner.RunAsync<UserSessions, bool>(
                (sessions, ct) => sessions.IsOpenAsync(user.UserId, user.SessionIssuedAtUtc, ct),
                cancellationToken).ConfigureAwait(false);
    }
}
