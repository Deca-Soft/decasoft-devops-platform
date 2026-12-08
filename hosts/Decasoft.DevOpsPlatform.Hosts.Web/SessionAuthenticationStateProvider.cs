using System.Security.Claims;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Users;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

// A circuit keeps the claims it opened with (https://learn.microsoft.com/aspnet/core/blazor/security/#server-side-blazor-authentication).
// An idle circuit reads nothing: the database is read when it opens or reconnects and before each operation (ScopedOperationRunner).
internal sealed partial class SessionAuthenticationStateProvider : RevalidatingServerAuthenticationStateProvider, IHostEnvironmentAuthenticationStateProvider
{
    private readonly IOptions<SignInSessionOptions> _options;
    private readonly IBackgroundOperationRunner _runner;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly IDisposable _subscription;
    private readonly CancellationTokenSource _closing = new();
    private readonly Lock _lock = new();
    private readonly Dictionary<int, (DateTimeOffset RevokedAtUtc, SessionEndReason? Reason)> _revoked = [];
    private volatile Task<AuthenticationState>? _state;
    private volatile bool _inCircuit;

    public SessionAuthenticationStateProvider(
        ILoggerFactory loggerFactory,
        IOptions<SignInSessionOptions> options,
        SessionEndNotifier sessionEnds,
        IBackgroundOperationRunner runner,
        TimeProvider time)
        : base(loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(sessionEnds);
        _options = options;
        _runner = runner;
        _time = time;
        _logger = loggerFactory.CreateLogger<SessionAuthenticationStateProvider>();
        AuthenticationStateChanged += state => _state = state;
        _subscription = sessionEnds.Subscribe(OnSessionsRevoked);
    }

    protected override TimeSpan RevalidationInterval => _options.Value.RevalidationInterval;

    public async Task CheckOpenedCircuitAsync(CancellationToken cancellationToken)
    {
        _inCircuit = true;
        if (CurrentUser() is { } user && !await IsOpenAsync(user, cancellationToken).ConfigureAwait(false))
        {
            EndSession(user);
        }
    }

    public void EndSession(SignedInUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        Remember(user.UserId, user.SessionIssuedAtUtc, reason: null);
        SignOutIfRevoked();
    }

    // Blazor hands a circuit its user here at start and on each reconnect, when its pages already listen: a sign-out raised
    // from inside that change would reach them before the change itself, so the user arrives already checked.
    void IHostEnvironmentAuthenticationStateProvider.SetAuthenticationState(Task<AuthenticationState> authenticationStateTask)
    {
        ArgumentNullException.ThrowIfNull(authenticationStateTask);
        SetAuthenticationState(CheckedAsync(authenticationStateTask, readSession: _inCircuit, _closing.Token));
        SignOutIfRevoked();
    }

    protected override Task<bool> ValidateAuthenticationStateAsync(AuthenticationState authenticationState, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authenticationState);

        return Task.FromResult(SignedInUser.FromPrincipal(authenticationState.User, _time.GetUtcNow()) is { } user && RevokedFor(user) is null);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _subscription.Dispose();
            _closing.Cancel();
        }

        base.Dispose(disposing);
    }

    private async Task<AuthenticationState> CheckedAsync(Task<AuthenticationState> arriving, bool readSession, CancellationToken cancellationToken)
    {
        var state = await arriving.ConfigureAwait(false);
        if (SignedInUser.FromPrincipal(state.User, _time.GetUtcNow()) is not { } user)
        {
            return state;
        }

        bool open;
        try
        {
            open = !readSession || await IsOpenAsync(user, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return state;
        }

        if (!open)
        {
            Remember(user.UserId, user.SessionIssuedAtUtc, reason: null);
        }

        return RevokedFor(user) is { } revocation ? new EndedSession(revocation.Reason) : state;
    }

    private async Task<bool> IsOpenAsync(SignedInUser user, CancellationToken cancellationToken)
    {
        try
        {
            return await _runner.RunAsync<UserSessions, bool>(
                (sessions, ct) => sessions.IsOpenAsync(user.UserId, user.SessionIssuedAtUtc, ct), cancellationToken).ConfigureAwait(false);
        }
        // Fails open: a database that blinks must not sign out every tab that reconnects, and each operation still reads the session.
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            LogCheckFailed(_logger, user.UserId, error.GetType().Name);
            return true;
        }
    }

    private void OnSessionsRevoked(SessionsRevoked revoked)
    {
        // Until the circuit has its user, every revocation is kept: the user may arrive with a session one ended.
        if (_state is { IsCompletedSuccessfully: true } && CurrentUser()?.UserId != revoked.UserId)
        {
            return;
        }

        Remember(revoked.UserId, revoked.RevokedAtUtc, revoked.Reason);
        SignOutIfRevoked();
    }

    private void Remember(int userId, DateTimeOffset revokedAtUtc, SessionEndReason? reason)
    {
        lock (_lock)
        {
            if (!_revoked.TryGetValue(userId, out var known) || revokedAtUtc > known.RevokedAtUtc)
            {
                _revoked[userId] = (revokedAtUtc, reason);
            }
        }
    }

    private void SignOutIfRevoked()
    {
        if (CurrentUser() is { } user && RevokedFor(user) is { } revocation)
        {
            SetAuthenticationState(Task.FromResult<AuthenticationState>(new EndedSession(revocation.Reason)));
        }
    }

    private SignedInUser? CurrentUser() =>
        _state is { IsCompletedSuccessfully: true } state ? SignedInUser.FromPrincipal(state.Result.User, _time.GetUtcNow()) : null;

    private (DateTimeOffset RevokedAtUtc, SessionEndReason? Reason)? RevokedFor(SignedInUser user)
    {
        lock (_lock)
        {
            return _revoked.TryGetValue(user.UserId, out var revocation) && user.SessionIssuedAtUtc <= revocation.RevokedAtUtc ? revocation : null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The session check of a circuit of user {UserId} failed with {ErrorType}; the circuit stays signed in, and its next operation checks the session.")]
    private static partial void LogCheckFailed(ILogger logger, int userId, string errorType);
}

/// <summary>The anonymous state of a circuit whose session ended; <c>Routes</c> words its message from the reason.</summary>
internal sealed class EndedSession(SessionEndReason? reason) : AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity()))
{
    /// <summary>Null when the database said the session ended: the row does not record why.</summary>
    public SessionEndReason? Reason { get; } = reason;
}

// Page requests give the provider their user too; Blazor creates circuit handlers in circuit scopes only, so only circuits read here.
internal sealed class SessionCheckCircuitHandler(AuthenticationStateProvider authentication) : CircuitHandler
{
    public override Task OnCircuitOpenedAsync(Circuit circuit, CancellationToken cancellationToken) =>
        authentication is SessionAuthenticationStateProvider sessions ? sessions.CheckOpenedCircuitAsync(cancellationToken) : Task.CompletedTask;
}
