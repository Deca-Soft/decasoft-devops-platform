using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

// A circuit keeps the claims it opened with; this signs it out once the session behind them has ended
// (https://learn.microsoft.com/aspnet/core/blazor/security/#server-side-blazor-authentication).
internal sealed class SessionAuthenticationStateProvider(
    ILoggerFactory loggerFactory,
    IOptions<SignInSessionOptions> options,
    TimeProvider time) : RevalidatingServerAuthenticationStateProvider(loggerFactory)
{
    protected override TimeSpan RevalidationInterval => options.Value.RevalidationInterval;

    protected override Task<bool> ValidateAuthenticationStateAsync(AuthenticationState authenticationState, CancellationToken cancellationToken) =>
        Task.FromResult(SignedInUser.FromPrincipal(authenticationState.User, time.GetUtcNow()) is not null);
}
