using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.WebTests;

// TestAuthenticationGuard with the InternalAgent scheme; it runs outside Testing only, so every host here is Production.
[TestClass]
public sealed class InternalAgentGuardTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void TheGuardAcceptsTheHostAsProgramBuildsIt(bool internalApi)
    {
        using var factory = new WebHostFactory("Production", settings: internalApi ? InternalAgentHost.ProductionSettings() : null);

        using var client = factory.CreateHttpsClient();

        Assert.IsNotNull(client);
    }

    [TestMethod]
    [DataRow("a second JwtBearer scheme", true, "'Bearer'")]
    [DataRow("a JwtBearer scheme under another name", false, "'Agents'")]
    [DataRow("another handler under the scheme's name", false, "'InternalAgent'")]
    public void TheGuardRefusesAnotherBearerScheme(string route, bool internalApi, string expected)
    {
        using var factory = new WebHostFactory("Production", settings: internalApi ? InternalAgentHost.ProductionSettings() : null, configureServices: services =>
        {
            switch (route)
            {
                case "a second JwtBearer scheme":
                    services.AddAuthentication().AddJwtBearer("Bearer");
                    break;
                case "a JwtBearer scheme under another name":
                    services.AddAuthentication().AddJwtBearer("Agents");
                    break;
                default:
                    services.AddAuthentication().AddScheme<JwtBearerOptions, SignsAnyoneInAsBearer>(WebHostFactory.InternalAgentScheme, configureOptions: null);
                    break;
            }
        });

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient(), route);

        Assert.Contains(expected, exception.Message, route);
    }

    [TestMethod]
    public void TheGuardRefusesTheSchemesHandlerReplacedInDependencyInjection()
    {
        using var factory = new WebHostFactory("Production", settings: InternalAgentHost.ProductionSettings(), configureServices: services =>
            services.AddTransient<JwtBearerHandler, SignsAnyoneInAsBearer>());

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient());

        Assert.Contains(nameof(SignsAnyoneInAsBearer), exception.Message);
    }

    [TestMethod]
    [DataRow(nameof(AuthenticationOptions.DefaultScheme))]
    [DataRow(nameof(AuthenticationOptions.DefaultAuthenticateScheme))]
    [DataRow(nameof(AuthenticationOptions.DefaultChallengeScheme))]
    [DataRow(nameof(AuthenticationOptions.DefaultForbidScheme))]
    [DataRow(nameof(AuthenticationOptions.DefaultSignInScheme))]
    [DataRow(nameof(AuthenticationOptions.DefaultSignOutScheme))]
    public void TheGuardRefusesTheSchemeAsAnyDefault(string setting)
    {
        using var factory = new WebHostFactory("Production", settings: InternalAgentHost.ProductionSettings(), configureServices: services =>
            services.Configure<AuthenticationOptions>(options => typeof(AuthenticationOptions).GetProperty(setting)!.SetValue(options, WebHostFactory.InternalAgentScheme)));

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient(), setting);

        Assert.Contains("default", exception.Message, setting);
        Assert.Contains("'InternalAgent'", exception.Message, setting);
    }

    [TestMethod]
    [DataRow("DefaultPolicy")]
    [DataRow("FallbackPolicy")]
    public void TheGuardRefusesTheSchemeInTheDefaultOrFallbackPolicy(string policy)
    {
        using var factory = new WebHostFactory("Production", settings: InternalAgentHost.ProductionSettings(), configureServices: services =>
            services.Configure<AuthorizationOptions>(options =>
            {
                if (policy == "DefaultPolicy")
                {
                    options.DefaultPolicy = new AuthorizationPolicyBuilder(options.DefaultPolicy).AddAuthenticationSchemes(WebHostFactory.InternalAgentScheme).Build();
                }
                else
                {
                    options.FallbackPolicy = new AuthorizationPolicyBuilder(options.FallbackPolicy!).AddAuthenticationSchemes(WebHostFactory.InternalAgentScheme).Build();
                }
            }));

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient(), policy);

        Assert.Contains(policy, exception.Message, policy);
    }

    [TestMethod]
    [DataRow("an events subclass", "Events")]
    [DataRow("an events type resolved from DI", "EventsType")]
    [DataRow("a message handler that signs in", "OnMessageReceived")]
    [DataRow("a token check added to Microsoft.Identity.Web's", "OnTokenValidated")]
    [DataRow("a challenge handler", "OnChallenge")]
    public void TheGuardRefusesTheSchemesEventsReplaced(string route, string expected)
    {
        using var factory = new WebHostFactory("Production", settings: InternalAgentHost.ProductionSettings(), configureServices: services =>
        {
            if (route == "an events type resolved from DI")
            {
                services.AddSingleton<AnyoneBearerEvents>();
            }

            services.PostConfigure<JwtBearerOptions>(WebHostFactory.InternalAgentScheme, options =>
            {
                switch (route)
                {
                    case "an events subclass":
                        options.Events = new AnyoneBearerEvents();
                        break;
                    case "an events type resolved from DI":
                        options.EventsType = typeof(AnyoneBearerEvents);
                        break;
                    case "a message handler that signs in":
                        options.Events.OnMessageReceived = context =>
                        {
                            context.Principal = AnyoneBearerEvents.Agent;
                            context.Success();
                            return Task.CompletedTask;
                        };
                        break;
                    case "a token check added to Microsoft.Identity.Web's":
                        options.Events.OnTokenValidated += context =>
                        {
                            context.Principal = AnyoneBearerEvents.Agent;
                            return Task.CompletedTask;
                        };
                        break;
                    default:
                        options.Events.OnChallenge = context =>
                        {
                            context.HandleResponse();
                            return Task.CompletedTask;
                        };
                        break;
                }
            });
        });

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient(), route);

        Assert.Contains(expected, exception.Message, route);
    }

    [TestMethod]
    [DataRow(nameof(JwtBearerOptions.ForwardDefault))]
    [DataRow(nameof(JwtBearerOptions.ForwardAuthenticate))]
    [DataRow(nameof(JwtBearerOptions.ForwardChallenge))]
    [DataRow(nameof(JwtBearerOptions.ForwardForbid))]
    [DataRow(nameof(JwtBearerOptions.ForwardSignIn))]
    [DataRow(nameof(JwtBearerOptions.ForwardSignOut))]
    [DataRow(nameof(JwtBearerOptions.ForwardDefaultSelector))]
    public void TheGuardRefusesAForwardSettingOnTheScheme(string setting)
    {
        using var factory = new WebHostFactory("Production", settings: InternalAgentHost.ProductionSettings(), configureServices: services =>
            services.PostConfigure<JwtBearerOptions>(WebHostFactory.InternalAgentScheme, options =>
            {
                if (setting == nameof(JwtBearerOptions.ForwardDefaultSelector))
                {
                    options.ForwardDefaultSelector = _ => "Cookies";
                }
                else
                {
                    typeof(JwtBearerOptions).GetProperty(setting)!.SetValue(options, "Cookies");
                }
            }));

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient(), setting);

        Assert.Contains(setting, exception.Message, setting);
    }

    [TestMethod]
    [DataRow("a handler of the test's own", true, nameof(SucceedsEveryRequirement))]
    [DataRow("an ASP.NET Core handler other than the pass-through one", false, nameof(DenyAnonymousAuthorizationRequirement))]
    [DataRow("an ASP.NET Core handler other than the pass-through one, with the scheme", true, nameof(DenyAnonymousAuthorizationRequirement))]
    [DataRow("a handler instance", true, nameof(IAuthorizationHandler))]
    public void TheGuardRefusesAnAuthorizationHandlerOffThePinnedList(string route, bool internalApi, string expected)
    {
        using var factory = new WebHostFactory("Production", settings: internalApi ? InternalAgentHost.ProductionSettings() : null, configureServices: services =>
        {
            switch (route)
            {
                case "a handler of the test's own":
                    services.AddSingleton<IAuthorizationHandler, SucceedsEveryRequirement>();
                    break;
                case "a handler instance":
                    services.AddSingleton<IAuthorizationHandler>(new AssertionRequirement(_ => true));
                    break;
                default:
                    services.AddSingleton<IAuthorizationHandler, DenyAnonymousAuthorizationRequirement>();
                    break;
            }
        });

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient(), route);

        Assert.Contains(expected, exception.Message, route);
    }

    [TestMethod]
    [DataRow("a post-configure action", true)]
    [DataRow("a post-configure action", false)]
    [DataRow("a post-configure type", true)]
    public void TheGuardRefusesAnAuthorizationPostConfigureOffThePinnedList(string route, bool internalApi)
    {
        using var factory = new WebHostFactory("Production", settings: internalApi ? InternalAgentHost.ProductionSettings() : null, configureServices: services =>
        {
            if (route == "a post-configure type")
            {
                services.AddSingleton<IPostConfigureOptions<AuthorizationOptions>, OpensEveryPage>();
            }
            else
            {
                services.PostConfigure<AuthorizationOptions>(options => options.FallbackPolicy = null);
            }
        });

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient(), route);

        Assert.Contains("IPostConfigureOptions<AuthorizationOptions>", exception.Message, route);
    }

    private sealed class SignsAnyoneInAsBearer(IOptionsMonitor<JwtBearerOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : JwtBearerHandler(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(AnyoneBearerEvents.Agent, Scheme.Name)));
    }

    private sealed class AnyoneBearerEvents : JwtBearerEvents
    {
        public static ClaimsPrincipal Agent =>
            new(new ClaimsIdentity(
                [new Claim("idtyp", "app"), new Claim("oid", InternalAgentHost.AgentsObjectId), new Claim("roles", "Agents.CatalogCaller")],
                "Anyone",
                "name",
                "roles"));

        public override Task MessageReceived(MessageReceivedContext context)
        {
            context.Principal = Agent;
            context.Success();
            return Task.CompletedTask;
        }
    }

    private sealed class SucceedsEveryRequirement : IAuthorizationHandler
    {
        public Task HandleAsync(AuthorizationHandlerContext context)
        {
            foreach (var requirement in context.PendingRequirements.ToArray())
            {
                context.Succeed(requirement);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class OpensEveryPage : IPostConfigureOptions<AuthorizationOptions>
    {
        public void PostConfigure(string? name, AuthorizationOptions options) => options.FallbackPolicy = null;
    }
}
