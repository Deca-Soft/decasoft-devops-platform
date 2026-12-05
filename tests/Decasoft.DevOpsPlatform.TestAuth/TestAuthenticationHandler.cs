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
            .. Options.Roles.Select(role => new Claim("roles", role)),
        ];
        var identity = new ClaimsIdentity(claims, SchemeName, nameType: "name", roleType: "roles");
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}
