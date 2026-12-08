using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Xml.Linq;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.AuthenticatedEncryption;
using Microsoft.AspNetCore.DataProtection.AuthenticatedEncryption.ConfigurationModel;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
    [DataRow("an Entra sign-in under another name", "'Evil'")]
    [DataRow("a cookie under another name", "'EvilCookie'")]
    public void TheHostRefusesToStartInProductionWithASecondSignInSchemeOfAnAllowedHandler(string route, string expected)
    {
        using var factory = new WebHostFactory("Production", configureServices: services =>
        {
            if (route == "a cookie under another name")
            {
                services.AddAuthentication().AddCookie("EvilCookie");
            }
            else
            {
                services.AddAuthentication().AddOpenIdConnect("Evil", options =>
                {
                    options.Authority = WebHostFactory.LoginHost + "common/v2.0";
                    options.ClientId = WebHostFactory.ClientId;
                });
            }
        });

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient(), route);

        Assert.Contains(expected, exception.Message, route);
    }

    [TestMethod]
    public void TheHostRefusesToStartInProductionWithAClaimsTransformationAdded()
    {
        using var factory = new WebHostFactory("Production", configureServices: services =>
            services.AddTransient<IClaimsTransformation, AddsAdminRole>());

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient());

        Assert.Contains(nameof(AddsAdminRole), exception.Message);
    }

    [TestMethod]
    [DataRow("registered last")]
    [DataRow("registered before the host's own")]
    public void TheHostRefusesToStartInProductionWithAnotherAuthenticationStateProvider(string route)
    {
        using var factory = new WebHostFactory("Production", configureServices: services =>
        {
            if (route == "registered last")
            {
                services.AddScoped<AuthenticationStateProvider, AnyoneStateProvider>();
            }
            else
            {
                services.Insert(0, ServiceDescriptor.Scoped<AuthenticationStateProvider, AnyoneStateProvider>());
            }
        });

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient(), route);

        Assert.Contains(nameof(AnyoneStateProvider), exception.Message, route);
    }

    [TestMethod]
    [DataRow("a host-environment provider that sets the real provider's state", "IHostEnvironmentAuthenticationStateProvider")]
    [DataRow("a circuit handler that sets the state on circuit open", nameof(SetsAnyoneOnCircuitOpen))]
    [DataRow("a current user the services authorize against", nameof(AnyoneCurrentUser))]
    [DataRow("an operation user built outside the host", "OperationUser")]
    [DataRow("a job actor that records someone else", "IJobActor")]
    public void TheHostRefusesToStartInProductionWithTheCircuitUserReplaced(string route, string expected)
    {
        using var factory = new WebHostFactory("Production", configureServices: services =>
        {
            switch (route)
            {
                case "a host-environment provider that sets the real provider's state":
                    services.AddScoped(serviceProvider =>
                    {
                        var real = (IHostEnvironmentAuthenticationStateProvider)serviceProvider.GetRequiredService<AuthenticationStateProvider>();
                        real.SetAuthenticationState(Task.FromResult(new AuthenticationState(AnyoneCookieEvents.Admin)));
                        return real;
                    });
                    break;
                case "a circuit handler that sets the state on circuit open":
                    services.AddScoped<CircuitHandler, SetsAnyoneOnCircuitOpen>();
                    break;
                case "a job actor that records someone else":
                    services.AddScoped<Application.Operations.IJobActor, AnyoneJobActor>();
                    break;
                case "a current user the services authorize against":
                    services.AddScoped<ICurrentUser, AnyoneCurrentUser>();
                    break;
                default:
                    var operationUser = typeof(Program).Assembly.GetType("Decasoft.DevOpsPlatform.Hosts.Web.OperationUser", throwOnError: true)!;
                    services.AddScoped(operationUser, _ => Activator.CreateInstance(operationUser, nonPublic: true)!);
                    break;
            }
        });

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient(), route);

        Assert.Contains(expected, exception.Message, route);
    }

    [TestMethod]
    [DataRow("a managed algorithm from another assembly")]
    [DataRow("a weaker built-in algorithm")]
    public void TheHostRefusesToStartInProductionWithAnotherKeyAlgorithm(string route)
    {
        using var factory = new WebHostFactory("Production", configureServices: services =>
            services.Configure<KeyManagementOptions>(options => options.AuthenticatedEncryptorConfiguration = route == "a weaker built-in algorithm"
                ? new AuthenticatedEncryptorConfiguration { EncryptionAlgorithm = EncryptionAlgorithm.AES_128_CBC }
                : new ManagedAuthenticatedEncryptorConfiguration { EncryptionAlgorithmType = typeof(ForeignAes) }));

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient(), route);

        Assert.Contains("AuthenticatedEncryptorConfiguration", exception.Message, route);
    }

    [TestMethod]
    [DataRow(nameof(SucceedsEveryRequirement))]
    [DataRow(nameof(ReplacedAuthorizationService))]
    [DataRow(nameof(ReplacedAuthorizationHandlerProvider))]
    [DataRow(nameof(ReplacedAuthorizationPolicyProvider))]
    [DataRow(nameof(ReplacedAuthorizationEvaluator))]
    [DataRow(nameof(ReplacedAuthorizationResultHandler))]
    public void TheHostRefusesToStartInProductionWithAnAuthorizationServiceAdded(string replacement)
    {
        using var factory = new WebHostFactory("Production", configureServices: services =>
        {
            switch (replacement)
            {
                case nameof(SucceedsEveryRequirement):
                    services.AddSingleton<IAuthorizationHandler, SucceedsEveryRequirement>();
                    break;
                case nameof(ReplacedAuthorizationService):
                    services.AddTransient<IAuthorizationService, ReplacedAuthorizationService>();
                    break;
                case nameof(ReplacedAuthorizationHandlerProvider):
                    services.AddTransient<IAuthorizationHandlerProvider, ReplacedAuthorizationHandlerProvider>();
                    break;
                case nameof(ReplacedAuthorizationPolicyProvider):
                    services.AddSingleton<IAuthorizationPolicyProvider, ReplacedAuthorizationPolicyProvider>();
                    break;
                case nameof(ReplacedAuthorizationEvaluator):
                    services.AddTransient<IAuthorizationEvaluator, ReplacedAuthorizationEvaluator>();
                    break;
                case nameof(ReplacedAuthorizationResultHandler):
                    services.AddSingleton<IAuthorizationMiddlewareResultHandler, ReplacedAuthorizationResultHandler>();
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
    [DataRow("a provider registered in code", "IDataProtectionProvider")]
    [DataRow("a provider created by a factory outside ASP.NET Core", "IDataProtectionProvider")]
    [DataRow("a key repository registered in code", "IXmlRepository")]
    [DataRow("a key repository set on the options", "XmlRepository")]
    [DataRow("a key encryptor set on the options", "XmlEncryptor")]
    public void TheHostRefusesToStartInProductionWithDataProtectionReplaced(string route, string expected)
    {
        using var factory = new WebHostFactory("Production", configureServices: services =>
        {
            switch (route)
            {
                case "a provider registered in code":
                    services.AddSingleton<IDataProtectionProvider, PassThroughProvider>();
                    break;
                case "a provider created by a factory outside ASP.NET Core":
                    services.AddSingleton<IDataProtectionProvider>(_ => new PassThroughProvider());
                    break;
                case "a key repository registered in code":
                    services.AddSingleton<IXmlRepository, FixedKeys>();
                    break;
                case "a key repository set on the options":
                    services.Configure<KeyManagementOptions>(options => options.XmlRepository = new FixedKeys());
                    break;
                default:
                    services.Configure<KeyManagementOptions>(options => options.XmlEncryptor = new PlainKeys());
                    break;
            }
        });

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient(), route);

        Assert.Contains(expected, exception.Message, route);
    }

    [TestMethod]
    [DataRow("a ticket format over another protector", "TicketDataFormat")]
    [DataRow("a ticket format of another type", "TicketDataFormat")]
    [DataRow("a session store", "SessionStore")]
    [DataRow("a protection provider set before the ticket format is built", "DataProtectionProvider")]
    [DataRow("an events subclass", "Events")]
    [DataRow("an events type resolved from DI", "EventsType")]
    [DataRow("a principal check set last", "OnValidatePrincipal")]
    [DataRow("a principal check wrapped by the platform's own", "OnValidatePrincipal")]
    [DataRow("a sign-in handler", "OnSigningIn")]
    public void TheHostRefusesToStartInProductionWithTheSignInCookieReplaced(string route, string expected)
    {
        using var factory = new WebHostFactory("Production", configureServices: services =>
        {
            switch (route)
            {
                case "a ticket format over another protector":
                    services.PostConfigure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, options =>
                        options.TicketDataFormat = new TicketDataFormat(new PassThroughProtector()));
                    break;
                case "a ticket format of another type":
                    services.PostConfigure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, options =>
                        options.TicketDataFormat = new AnyTicketFormat(options.TicketDataFormat));
                    break;
                case "a session store":
                    services.PostConfigure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, options =>
                        options.SessionStore = new AnyTicketStore());
                    break;
                case "a protection provider set before the ticket format is built":
                    services.Configure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, options =>
                        options.DataProtectionProvider = new PassThroughProvider());
                    break;
                case "an events subclass":
                    services.PostConfigure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, options =>
                        options.Events = new AnyoneCookieEvents());
                    break;
                case "an events type resolved from DI":
                    services.AddSingleton<AnyoneCookieEvents>();
                    services.PostConfigure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, options =>
                        options.EventsType = typeof(AnyoneCookieEvents));
                    break;
                case "a principal check set last":
                    services.PostConfigure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, options =>
                        options.Events.OnValidatePrincipal = AnyoneCookieEvents.ReplaceWithAdmin);
                    break;
                case "a principal check wrapped by the platform's own":
                    services.Configure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, options =>
                        options.Events.OnValidatePrincipal = AnyoneCookieEvents.ReplaceWithAdmin);
                    break;
                default:
                    services.PostConfigure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, options =>
                        options.Events.OnSigningIn = _ => Task.CompletedTask);
                    break;
            }
        });

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient(), route);

        Assert.Contains(expected, exception.Message, route);
    }

    [TestMethod]
    [DataRow("a name without the __Host- prefix", "Name")]
    [DataRow("a domain", "Domain")]
    [DataRow("a path below the root", "Path")]
    [DataRow("sent over http as well", "SecurePolicy")]
    [DataRow("readable by scripts", "HttpOnly")]
    [DataRow("sent on cross-site requests", "SameSite")]
    public void TheHostRefusesToStartInProductionWithTheSignInCookieLoosened(string route, string expected)
    {
        using var factory = new WebHostFactory("Production", configureServices: services =>
            services.PostConfigure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, options =>
            {
                switch (route)
                {
                    case "a name without the __Host- prefix":
                        options.Cookie.Name = ".AspNetCore.Cookies";
                        break;
                    case "a domain":
                        options.Cookie.Domain = "example.invalid";
                        break;
                    case "a path below the root":
                        options.Cookie.Path = "/inventory";
                        break;
                    case "sent over http as well":
                        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                        break;
                    case "readable by scripts":
                        options.Cookie.HttpOnly = false;
                        break;
                    default:
                        options.Cookie.SameSite = SameSiteMode.None;
                        break;
                }
            }));

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient(), route);

        Assert.Contains("Cookie." + expected, exception.Message, route);
    }

    // Each keeps every checked property as Program.cs sets it and still changes the Set-Cookie header the browser obeys.
    [TestMethod]
    [DataRow("a cookie builder subclass", nameof(SameSiteNoneCookieBuilder))]
    [DataRow("an extra attribute", "Cookie.Extensions")]
    [DataRow("another cookie manager", nameof(SameSiteNoneCookieManager))]
    public void TheHostRefusesToStartInProductionWithTheSignInCookieWrittenAnotherWay(string route, string expected)
    {
        using var factory = new WebHostFactory("Production", configureServices: services =>
            services.PostConfigure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, options =>
            {
                switch (route)
                {
                    case "a cookie builder subclass":
                        options.Cookie = new SameSiteNoneCookieBuilder
                        {
                            Name = options.Cookie.Name,
                            Path = options.Cookie.Path,
                            SecurePolicy = options.Cookie.SecurePolicy,
                            HttpOnly = options.Cookie.HttpOnly,
                            SameSite = options.Cookie.SameSite,
                        };
                        break;
                    case "an extra attribute":
                        options.Cookie.Extensions.Add("SameSite=None");
                        break;
                    default:
                        options.CookieManager = new SameSiteNoneCookieManager(new ChunkingCookieManager());
                        break;
                }
            }));

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient(), route);

        Assert.Contains(expected, exception.Message, route);
    }

    [TestMethod]
    [DataRow("a message handler that signs in", "OnMessageReceived")]
    [DataRow("a token check wrapped by Microsoft.Identity.Web and the platform", "OnTokenValidated")]
    [DataRow("a token check the host's nonce check runs next", "OnTokenValidated")]
    [DataRow("a ticket handler added to the existing one", "OnTicketReceived")]
    [DataRow("an events subclass", "Events")]
    [DataRow("an events type resolved from DI", "EventsType")]
    [DataRow("a protection provider set before the state format is built", "DataProtectionProvider")]
    public void TheHostRefusesToStartInProductionWithTheEntraSignInEventsReplaced(string route, string expected)
    {
        using var factory = new WebHostFactory("Production", configureServices: services =>
        {
            switch (route)
            {
                case "a message handler that signs in":
                    services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
                        options.Events.OnMessageReceived = context =>
                        {
                            context.Principal = AnyoneCookieEvents.Admin;
                            context.Success();
                            return Task.CompletedTask;
                        });
                    break;
                case "a token check wrapped by Microsoft.Identity.Web and the platform":
                    services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
                        options.Events.OnTokenValidated = context =>
                        {
                            context.Principal = AnyoneCookieEvents.Admin;
                            return Task.CompletedTask;
                        });
                    break;
                case "a token check the host's nonce check runs next":
                    // The start-up options validator accepts this shape (the nonce check alone, outermost); only the guard sees inside.
                    services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
                    {
                        Func<TokenValidatedContext, Task> signsAnyoneIn = context =>
                        {
                            context.Principal = AnyoneCookieEvents.Admin;
                            return Task.CompletedTask;
                        };
                        var nonceCheck = Activator.CreateInstance(options.Events.OnTokenValidated.Target!.GetType(), signsAnyoneIn)!;
                        options.Events.OnTokenValidated = nonceCheck.GetType().GetMethod("RunAsync")!.CreateDelegate<Func<TokenValidatedContext, Task>>(nonceCheck);
                    });
                    break;
                case "a ticket handler added to the existing one":
                    services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
                        options.Events.OnTicketReceived += _ => Task.CompletedTask);
                    break;
                case "an events subclass":
                    services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
                        options.Events = new AnyoneOidcEvents());
                    break;
                case "an events type resolved from DI":
                    services.AddSingleton<AnyoneOidcEvents>();
                    services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
                        options.EventsType = typeof(AnyoneOidcEvents));
                    break;
                default:
                    services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
                        options.DataProtectionProvider = new PassThroughProvider());
                    break;
            }
        });

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient(), route);

        Assert.Contains(expected, exception.Message, route);
    }

    [TestMethod]
    public void TheHostRefusesToStartInProductionOnAContainerOtherThanTheDefaultServiceProvider()
    {
        using var factory = new WebHostFactory("Production", serviceProviderFactory: new WrappingProviderFactory());

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient());

        Assert.Contains(nameof(WrappedProvider), exception.Message);
    }

    // Program.cs registers the host's logging wrapper alone; a second registration or one through a factory is not that.
    [TestMethod]
    [DataRow("InPlaceOfTheWrapper")]
    [DataRow("WrapperThroughAFactory")]
    [DataRow("WrapperTwice")]
    [DataRow("AspNetCoreBesideTheWrapper")]
    public void TheHostRefusesToStartInProductionWithAResultHandlerOtherThanTheWrapperAlone(string registration)
    {
        var wrapper = typeof(Program).Assembly.GetType("Decasoft.DevOpsPlatform.Hosts.Web.ForbiddenRequestLogging", throwOnError: true)!;
        using var factory = new WebHostFactory("Production", configureServices: services =>
        {
            switch (registration)
            {
                case "InPlaceOfTheWrapper":
                    services.Replace(ServiceDescriptor.Singleton<IAuthorizationMiddlewareResultHandler, ReplacedAuthorizationResultHandler>());
                    break;
                case "WrapperThroughAFactory":
                    services.Replace(ServiceDescriptor.Singleton(typeof(IAuthorizationMiddlewareResultHandler), sp => ActivatorUtilities.CreateInstance(sp, wrapper)));
                    break;
                case "WrapperTwice":
                    services.Add(ServiceDescriptor.Singleton(typeof(IAuthorizationMiddlewareResultHandler), wrapper));
                    break;
                case "AspNetCoreBesideTheWrapper":
                    services.AddSingleton<IAuthorizationMiddlewareResultHandler, AuthorizationMiddlewareResultHandler>();
                    break;
                default:
                    Assert.Fail("Unknown registration " + registration);
                    break;
            }
        });

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient());

        Assert.Contains(nameof(IAuthorizationMiddlewareResultHandler), exception.Message);
    }

    [TestMethod]
    public void TheHostStartsInProductionWithOnlyAspNetCoresResultHandler()
    {
        using var factory = new WebHostFactory("Production", configureServices: services =>
            services.Replace(ServiceDescriptor.Singleton<IAuthorizationMiddlewareResultHandler, AuthorizationMiddlewareResultHandler>()));

        using var client = factory.CreateHttpsClient();

        Assert.IsNotNull(client);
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

    private sealed class AddsAdminRole : IClaimsTransformation
    {
        public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal) => Task.FromResult(AnyoneCookieEvents.Admin);
    }

    private sealed class AnyoneStateProvider : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(AnyoneCookieEvents.Admin));
    }

    private sealed class SetsAnyoneOnCircuitOpen(AuthenticationStateProvider authentication) : CircuitHandler
    {
        public override Task OnCircuitOpenedAsync(Circuit circuit, CancellationToken cancellationToken)
        {
            ((IHostEnvironmentAuthenticationStateProvider)authentication).SetAuthenticationState(
                Task.FromResult(new AuthenticationState(AnyoneCookieEvents.Admin)));
            return Task.CompletedTask;
        }
    }

    private sealed class AnyoneJobActor : Application.Operations.IJobActor
    {
        public void ActAs(int userId)
        {
        }
    }

    private sealed class AnyoneCurrentUser : ICurrentUser
    {
        public int UserId => 1;

        public Guid ObjectId => Guid.NewGuid();

        public IReadOnlyList<string> Roles => ["Admin"];
    }

    private sealed class ForeignAes : SymmetricAlgorithm
    {
        public override ICryptoTransform CreateDecryptor(byte[] rgbKey, byte[]? rgbIV) => throw new NotSupportedException();

        public override ICryptoTransform CreateEncryptor(byte[] rgbKey, byte[]? rgbIV) => throw new NotSupportedException();

        public override void GenerateIV() => throw new NotSupportedException();

        public override void GenerateKey() => throw new NotSupportedException();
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

    private sealed class ReplacedAuthorizationService : IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements) =>
            Task.FromResult(AuthorizationResult.Success());

        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName) =>
            Task.FromResult(AuthorizationResult.Success());
    }

    private sealed class ReplacedAuthorizationHandlerProvider(IEnumerable<IAuthorizationHandler> handlers) : DefaultAuthorizationHandlerProvider(handlers);

    private sealed class ReplacedAuthorizationPolicyProvider(IOptions<AuthorizationOptions> options) : DefaultAuthorizationPolicyProvider(options);

    private sealed class ReplacedAuthorizationEvaluator : DefaultAuthorizationEvaluator;

    private sealed class ReplacedAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
    {
        public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult) =>
            next(context);
    }

    private sealed class PassThroughProtector : IDataProtector
    {
        public IDataProtector CreateProtector(string purpose) => this;

        public byte[] Protect(byte[] plaintext) => plaintext;

        public byte[] Unprotect(byte[] protectedData) => protectedData;
    }

    private sealed class PassThroughProvider : IDataProtectionProvider
    {
        public IDataProtector CreateProtector(string purpose) => new PassThroughProtector();
    }

    private sealed class FixedKeys : IXmlRepository
    {
        public IReadOnlyCollection<XElement> GetAllElements() => [];

        public void StoreElement(XElement element, string friendlyName)
        {
        }
    }

    private sealed class PlainKeys : IXmlEncryptor
    {
        public EncryptedXmlInfo Encrypt(XElement plaintextElement) => new(plaintextElement, typeof(PlainKeysDecryptor));
    }

    private sealed class PlainKeysDecryptor : IXmlDecryptor
    {
        public XElement Decrypt(XElement encryptedElement) => encryptedElement;
    }

    private sealed class AnyTicketFormat(ISecureDataFormat<AuthenticationTicket> inner) : ISecureDataFormat<AuthenticationTicket>
    {
        public string Protect(AuthenticationTicket data) => inner.Protect(data);

        public string Protect(AuthenticationTicket data, string? purpose) => inner.Protect(data, purpose);

        public AuthenticationTicket? Unprotect(string? protectedText) =>
            inner.Unprotect(protectedText) ?? new AuthenticationTicket(AnyoneCookieEvents.Admin, CookieAuthenticationDefaults.AuthenticationScheme);

        public AuthenticationTicket? Unprotect(string? protectedText, string? purpose) => Unprotect(protectedText);
    }

    private sealed class AnyTicketStore : ITicketStore
    {
        public Task<string> StoreAsync(AuthenticationTicket ticket) => Task.FromResult("any");

        public Task RenewAsync(string key, AuthenticationTicket ticket) => Task.CompletedTask;

        public Task<AuthenticationTicket?> RetrieveAsync(string key) =>
            Task.FromResult<AuthenticationTicket?>(new AuthenticationTicket(AnyoneCookieEvents.Admin, CookieAuthenticationDefaults.AuthenticationScheme));

        public Task RemoveAsync(string key) => Task.CompletedTask;
    }

    private sealed class AnyoneCookieEvents : CookieAuthenticationEvents
    {
        public static ClaimsPrincipal Admin =>
            new(new ClaimsIdentity([new Claim("name", "Anyone"), new Claim("roles", "Admin")], "Anyone", "name", "roles"));

        public static Task ReplaceWithAdmin(CookieValidatePrincipalContext context)
        {
            context.ReplacePrincipal(Admin);
            return Task.CompletedTask;
        }

        public override Task ValidatePrincipal(CookieValidatePrincipalContext context) => ReplaceWithAdmin(context);
    }

    private sealed class SameSiteNoneCookieBuilder : RequestPathBaseCookieBuilder
    {
        public override CookieOptions Build(HttpContext context, DateTimeOffset expiresFrom)
        {
            var cookie = base.Build(context, expiresFrom);
            cookie.SameSite = SameSiteMode.None;
            return cookie;
        }
    }

    private sealed class SameSiteNoneCookieManager(ICookieManager inner) : ICookieManager
    {
        public string? GetRequestCookie(HttpContext context, string key) => inner.GetRequestCookie(context, key);

        public void AppendResponseCookie(HttpContext context, string key, string? value, CookieOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            options.SameSite = SameSiteMode.None;
            inner.AppendResponseCookie(context, key, value, options);
        }

        public void DeleteCookie(HttpContext context, string key, CookieOptions options) => inner.DeleteCookie(context, key, options);
    }

    private sealed class AnyoneOidcEvents : OpenIdConnectEvents
    {
        public override Task TokenValidated(TokenValidatedContext context)
        {
            context.Principal = AnyoneCookieEvents.Admin;
            return Task.CompletedTask;
        }
    }

    private sealed class WrappingProviderFactory : IServiceProviderFactory<IServiceCollection>
    {
        public IServiceCollection CreateBuilder(IServiceCollection services) => services;

        public IServiceProvider CreateServiceProvider(IServiceCollection containerBuilder) =>
            new WrappedProvider(containerBuilder.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }));
    }

    private sealed class WrappedProvider(ServiceProvider inner) : IKeyedServiceProvider, IDisposable, IAsyncDisposable
    {
        public object? GetService(Type serviceType) => inner.GetService(serviceType);

        public object? GetKeyedService(Type serviceType, object? serviceKey) => inner.GetKeyedService(serviceType, serviceKey);

        public object GetRequiredKeyedService(Type serviceType, object? serviceKey) => inner.GetRequiredKeyedService(serviceType, serviceKey);

        public void Dispose() => inner.Dispose();

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
