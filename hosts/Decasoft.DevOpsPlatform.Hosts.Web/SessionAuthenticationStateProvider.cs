using System.Security.Claims;
using Decasoft.DevOpsPlatform.Application.Users;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

// A circuit keeps the claims it opened with (https://learn.microsoft.com/aspnet/core/blazor/security/#server-side-blazor-authentication).
// It signs out when this process ends the user's sessions, or at the next interval once its session has expired. Neither reads
// the database, so an idle tab costs none; operations and requests still check it there (ScopedOperationRunner, PlatformSignIn).
internal sealed class SessionAuthenticationStateProvider : RevalidatingServerAuthenticationStateProvider
{
    private readonly IOptions<SignInSessionOptions> _options;
    private readonly TimeProvider _time;
    private readonly IDisposable _subscription;
    private readonly Lock _lock = new();
    private readonly Dictionary<int, DateTimeOffset> _revokedAtUtc = [];
    private volatile Task<AuthenticationState>? _state;

    public SessionAuthenticationStateProvider(
        ILoggerFactory loggerFactory,
        IOptions<SignInSessionOptions> options,
        SessionEndNotifier sessionEnds,
        TimeProvider time)
        : base(loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(sessionEnds);
        _options = options;
        _time = time;
        AuthenticationStateChanged += state => _state = state;
        _subscription = sessionEnds.Subscribe(OnSessionsRevoked);
    }

    protected override TimeSpan RevalidationInterval => _options.Value.RevalidationInterval;

    protected override Task<bool> ValidateAuthenticationStateAsync(AuthenticationState authenticationState, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authenticationState);

        return Task.FromResult(SignedInUser.FromPrincipal(authenticationState.User, _time.GetUtcNow()) is { } user && !IsRevoked(user));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _subscription.Dispose();
        }

        base.Dispose(disposing);
    }

    private void OnSessionsRevoked(SessionsRevoked revoked)
    {
        // Until the circuit has its user, every revocation is kept for revalidation: the user may arrive with a session one ended.
        if (_state is { IsCompletedSuccessfully: true } && CurrentUser()?.UserId != revoked.UserId)
        {
            return;
        }

        lock (_lock)
        {
            if (!_revokedAtUtc.TryGetValue(revoked.UserId, out var known) || revoked.RevokedAtUtc > known)
            {
                _revokedAtUtc[revoked.UserId] = revoked.RevokedAtUtc;
            }
        }

        SignOutIfRevoked();
    }

    private void SignOutIfRevoked()
    {
        if (CurrentUser() is { } user && IsRevoked(user))
        {
            SetAuthenticationState(Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity()))));
        }
    }

    private SignedInUser? CurrentUser() =>
        _state is { IsCompletedSuccessfully: true } state ? SignedInUser.FromPrincipal(state.Result.User, _time.GetUtcNow()) : null;

    private bool IsRevoked(SignedInUser user)
    {
        lock (_lock)
        {
            return _revokedAtUtc.TryGetValue(user.UserId, out var revokedAtUtc) && user.SessionIssuedAtUtc <= revokedAtUtc;
        }
    }
}
