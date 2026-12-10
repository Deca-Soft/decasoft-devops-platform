using System.Globalization;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.TestAuth;

public sealed class TestAuthenticationOptions : AuthenticationSchemeOptions
{
    public IReadOnlyList<string> Roles { get; set; } = [TestAuthenticationHandler.DefaultRole];
}

public sealed class TestAuthenticationHandler(
    IOptionsMonitor<TestAuthenticationOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<TestAuthenticationOptions>(options, logger, encoder)
{
    public const string SchemeName = "Test";
    public const string UserName = "Test User";
    public const string DefaultRole = "Requester";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        Claim[] claims =
        [
            new("name", UserName),
            new("oid", "00000000-0000-0000-0000-000000000001"),
            // SignalR (ASP.NET Core 10.0.16+) compares the negotiate and connect users by sub, else by every claim;
            // the session times below change per request, so the test user needs a fixed sub.
            new("sub", "test-user-subject"),
            // The session claims the real sign-in adds (docs/18: the same claims). No Users row backs user 1, so an
            // operation from this identity is still refused.
            new("platform_user_id", "1"),
            new("platform_session_issued", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)),
            new("platform_session_expires", DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            .. Options.Roles.Select(role => new Claim("roles", role)),
        ];
        var identity = new ClaimsIdentity(claims, SchemeName, nameType: "name", roleType: "roles");
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}
