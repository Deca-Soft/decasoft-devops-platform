using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed class TestAuthenticationGuardTests
{
    [TestMethod]
    [DataRow("Development")]
    [DataRow("Production")]
    [DataRow("Staging")]
    public void TheHostRefusesToStartWithATestSchemeOutsideTesting(string environment)
    {
        using var factory = new WebHostFactory(environment, useTestAuthentication: true);

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient());

        Assert.Contains("'Test' comes from a test assembly", exception.Message);
    }

    [TestMethod]
    [DataRow("Development")]
    [DataRow("Production")]
    public void TheHostRefusesToStartOutsideTestingWithASchemeFromAnyOtherAssembly(string environment)
    {
        using var factory = new WebHostFactory(environment, configureServices: services =>
            services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, SignsAnyoneIn>("Renamed", configureOptions: null));

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient());

        Assert.Contains("'Renamed'", exception.Message);
    }

    [TestMethod]
    [DataRow(nameof(SignsAnyoneInAsCookie))]
    [DataRow(nameof(ReplacedHandlerProvider))]
    [DataRow(nameof(ReplacedAuthenticationService))]
    [DataRow(nameof(ReplacedPolicyEvaluator))]
    [DataRow(nameof(ReplacedSchemeProvider))]
    public void TheHostRefusesToStartInProductionWithASignInServiceReplaced(string replacement)
    {
        using var factory = new WebHostFactory("Production", configureServices: services =>
        {
            switch (replacement)
            {
                case nameof(SignsAnyoneInAsCookie):
                    services.AddTransient<CookieAuthenticationHandler, SignsAnyoneInAsCookie>();
                    break;
                case nameof(ReplacedHandlerProvider):
                    services.AddScoped<IAuthenticationHandlerProvider, ReplacedHandlerProvider>();
                    break;
                case nameof(ReplacedAuthenticationService):
                    services.AddScoped<IAuthenticationService, ReplacedAuthenticationService>();
                    break;
                case nameof(ReplacedPolicyEvaluator):
                    services.AddTransient<IPolicyEvaluator, ReplacedPolicyEvaluator>();
                    break;
                case nameof(ReplacedSchemeProvider):
                    services.AddSingleton<IAuthenticationSchemeProvider, ReplacedSchemeProvider>();
                    break;
                default:
                    Assert.Fail("Unknown replacement " + replacement);
                    break;
            }
        });

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient());

        Assert.Contains(replacement, exception.Message);
    }

    [TestMethod]
    [DataRow("Development")]
    [DataRow("Production")]
    public void TheHostStartsOutsideTestingWithoutATestScheme(string environment)
    {
        using var factory = new WebHostFactory(environment);

        using var client = factory.CreateHttpsClient();

        Assert.IsNotNull(client);
    }

    // A test handler that lives outside any *.TestAuth assembly.
    private sealed class SignsAnyoneIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    }

    // Resolved by the type the real cookie scheme names, so the scheme list alone looks unchanged.
    private sealed class SignsAnyoneInAsCookie(IOptionsMonitor<CookieAuthenticationOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : CookieAuthenticationHandler(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity([new Claim("name", "Anyone"), new Claim("roles", "Admin")], Scheme.Name, "name", "roles");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    private sealed class ReplacedHandlerProvider(IAuthenticationSchemeProvider schemes) : AuthenticationHandlerProvider(schemes);

    private sealed class ReplacedAuthenticationService(
        IAuthenticationSchemeProvider schemes,
        IAuthenticationHandlerProvider handlers,
        IClaimsTransformation transform,
        IOptions<AuthenticationOptions> options) : AuthenticationService(schemes, handlers, transform, options);

    private sealed class ReplacedPolicyEvaluator(IAuthorizationService authorization) : PolicyEvaluator(authorization);

    private sealed class ReplacedSchemeProvider(IOptions<AuthenticationOptions> options) : AuthenticationSchemeProvider(options);
}
