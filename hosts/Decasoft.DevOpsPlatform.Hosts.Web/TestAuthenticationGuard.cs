using System.Reflection;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Components.Authorization;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Hosts.Web.InternalAgent;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Web;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

internal static class TestAuthenticationGuard
{
    public const string TestingEnvironment = "Testing";

    // The only schemes Program.cs signs in with; a second scheme of the same handler would bring its own authority or cookie.
    private static readonly (string Name, Type Handler)[] SignInSchemes =
    [
        (OpenIdConnectDefaults.AuthenticationScheme, typeof(OpenIdConnectHandler)),
        (CookieAuthenticationDefaults.AuthenticationScheme, typeof(CookieAuthenticationHandler)),
        (InternalAgentAuthentication.SchemeName, typeof(JwtBearerHandler)),
    ];

    private static readonly (Type Service, Type Framework)[] SignInServices =
    [
        (typeof(IAuthenticationSchemeProvider), typeof(AuthenticationSchemeProvider)),
        (typeof(IAuthenticationHandlerProvider), typeof(AuthenticationHandlerProvider)),
        (typeof(IAuthenticationService), typeof(AuthenticationService)),
        (typeof(IClaimsTransformation), typeof(NoopClaimsTransformation)),
        (typeof(IPolicyEvaluator), typeof(PolicyEvaluator)),
        (typeof(IAuthorizationService), typeof(DefaultAuthorizationService)),
        (typeof(IAuthorizationHandlerProvider), typeof(DefaultAuthorizationHandlerProvider)),
        (typeof(IAuthorizationPolicyProvider), typeof(DefaultAuthorizationPolicyProvider)),
        (typeof(IAuthorizationEvaluator), typeof(DefaultAuthorizationEvaluator)),
    ];

    private static readonly Assembly IdentityWeb = typeof(MicrosoftIdentityWebApiAuthenticationBuilder).Assembly;

    // Exact types for the locked Microsoft.Identity.Web 4.18.0: its web API registration adds these two scope handlers
    // and the two post-configures that combine the default policy with their requirements. A new version must be pinned on purpose.
    private static readonly Type[] PinnedAuthorizationHandlers =
    [
        typeof(PassThroughAuthorizationHandler),
        IdentityWeb.GetType("Microsoft.Identity.Web.ScopeAuthorizationHandler", throwOnError: true)!,
        IdentityWeb.GetType("Microsoft.Identity.Web.ScopeOrAppPermissionAuthorizationHandler", throwOnError: true)!,
    ];

    private static readonly Type[] PinnedAuthorizationPostConfigures =
    [
        IdentityWeb.GetType("Microsoft.Identity.Web.RequireScopeOptions", throwOnError: true)!,
        IdentityWeb.GetType("Microsoft.Identity.Web.RequireScopeOrAppPermissionOptions", throwOnError: true)!,
    ];

    private static readonly Assembly Host = typeof(TestAuthenticationGuard).Assembly;

    private static readonly Assembly BlazorServer = typeof(CircuitHandler).Assembly;

    // Reads registrations instead of resolving: the authentication service and handler provider are scoped, and only the operation runners open scopes (docs/17).
    public static async Task ThrowIfTestSchemeOutsideTestingAsync(IServiceProvider services, IServiceCollection registrations, IHostEnvironment environment)
    {
        if (environment.IsEnvironment(TestingEnvironment))
        {
            return;
        }

        // Another container answers from registrations this collection never shows (docs/17 "Security patterns in code").
        if (services.GetType() != typeof(ServiceProvider))
        {
            throw new InvalidOperationException(
                $"The services come from {services.GetType().FullName}, set by an IServiceProviderFactory instead of the default container, "
                + $"and are refused outside the '{TestingEnvironment}' environment.");
        }

        foreach (var (service, framework) in SignInServices)
        {
            foreach (var registration in Registered(registrations, service))
            {
                // ASP.NET Core registers an internal subclass of AuthenticationService, so the assembly is compared, not the type.
                if (registration.ImplementationType?.Assembly != framework.Assembly)
                {
                    throw new InvalidOperationException(
                        $"{service.Name} is registered as {Describe(registration)}, not by ASP.NET Core, and is refused outside the '{TestingEnvironment}' environment.");
                }
            }
        }

        ThrowIfNotPinned(registrations, typeof(IAuthorizationHandler), nameof(IAuthorizationHandler), PinnedAuthorizationHandlers);
        ThrowIfNotPinned(registrations, typeof(IPostConfigureOptions<AuthorizationOptions>), "IPostConfigureOptions<AuthorizationOptions>", PinnedAuthorizationPostConfigures);
        ThrowIfResultHandlerReplaced(registrations);
        DataProtectionGuard.ThrowIfReplaced(services, registrations);

        var schemeProvider = services.GetRequiredService<IAuthenticationSchemeProvider>();
        var schemes = await schemeProvider.GetAllSchemesAsync();
        var otherScheme = schemes.FirstOrDefault(scheme => !SignInSchemes.Contains((scheme.Name, scheme.HandlerType)));
        if (otherScheme is not null)
        {
            throw new InvalidOperationException(
                $"Authentication scheme '{otherScheme.Name}' comes from a test assembly or another handler or name this host does not sign in with "
                + $"({otherScheme.HandlerType.FullName}), and is refused outside the '{TestingEnvironment}' environment.");
        }

        await ThrowIfInternalAgentOpensPagesAsync(schemeProvider, services.GetRequiredService<IOptions<AuthorizationOptions>>().Value);
        ThrowIfStateProviderReplaced(registrations);
        ThrowIfDeclaredElsewhere(registrations, typeof(IHostEnvironmentAuthenticationStateProvider), BlazorServer);
        ThrowIfDeclaredElsewhere(registrations, typeof(CircuitHandler), BlazorServer, Host);
        ThrowIfDeclaredElsewhere(registrations, typeof(ICurrentUser), Host);
        ThrowIfDeclaredElsewhere(registrations, typeof(OperationUser), Host);
        ThrowIfDeclaredElsewhere(registrations, typeof(IJobActor), Host);

        // The handler provider asks DI for the scheme's handler type first, so a registration could swap the handler behind the name.
        foreach (var scheme in schemes)
        {
            foreach (var registration in Registered(registrations, scheme.HandlerType))
            {
                if (registration.ImplementationType != scheme.HandlerType)
                {
                    throw new InvalidOperationException(
                        $"Authentication scheme '{scheme.Name}' has its handler registered as {Describe(registration)} instead of {scheme.HandlerType.FullName}, "
                        + $"and is refused outside the '{TestingEnvironment}' environment.");
                }
            }
        }

        SignInSchemeOptionsGuard.ThrowIfReplaced(services, schemes);
    }

    // An instance or a factory counts as off the list: whoever created it chose what it does.
    private static void ThrowIfNotPinned(IServiceCollection registrations, Type service, string serviceName, Type[] pinned)
    {
        foreach (var registration in Registered(registrations, service))
        {
            if (registration.ImplementationType is not { } implementation || !pinned.Contains(implementation))
            {
                throw new InvalidOperationException(
                    $"{serviceName} is registered as {Describe(registration)}, not one of the types ASP.NET Core and Microsoft.Identity.Web register, "
                    + $"and is refused outside the '{TestingEnvironment}' environment.");
            }
        }
    }

    // Read as resolved, after every Configure and PostConfigure: a bearer token must never sign anyone in to a page.
    private static async Task ThrowIfInternalAgentOpensPagesAsync(IAuthenticationSchemeProvider schemes, AuthorizationOptions authorization)
    {
        var defaults = new (string Setting, AuthenticationScheme? Scheme)[]
        {
            ("default authenticate scheme", await schemes.GetDefaultAuthenticateSchemeAsync()),
            ("default challenge scheme", await schemes.GetDefaultChallengeSchemeAsync()),
            ("default forbid scheme", await schemes.GetDefaultForbidSchemeAsync()),
            ("default sign-in scheme", await schemes.GetDefaultSignInSchemeAsync()),
            ("default sign-out scheme", await schemes.GetDefaultSignOutSchemeAsync()),
        };
        foreach (var (setting, scheme) in defaults.Where(entry => entry.Scheme?.Name == InternalAgentAuthentication.SchemeName))
        {
            throw new InvalidOperationException(
                $"Authentication scheme '{scheme!.Name}' is the {setting}, and is refused outside the '{TestingEnvironment}' environment.");
        }

        foreach (var (setting, policy) in new[] { ("DefaultPolicy", authorization.DefaultPolicy), ("FallbackPolicy", authorization.FallbackPolicy) })
        {
            if (policy?.AuthenticationSchemes.Contains(InternalAgentAuthentication.SchemeName, StringComparer.Ordinal) == true)
            {
                throw new InvalidOperationException(
                    $"AuthorizationOptions.{setting} authenticates with '{InternalAgentAuthentication.SchemeName}', and is refused outside the '{TestingEnvironment}' environment.");
            }
        }
    }

    // By exact type, not assembly: the result handler decides what a denied request gets, so a new host type has to be allowed on purpose.
    private static void ThrowIfResultHandlerReplaced(IServiceCollection registrations)
    {
        var handlers = Registered(registrations, typeof(IAuthorizationMiddlewareResultHandler)).ToList();
        var onlyTheHostWrapper = handlers is [{ ImplementationType: var wrapper }] && wrapper == typeof(ForbiddenRequestLogging);
        var notAspNetCore = handlers.Where(descriptor => descriptor.ImplementationType?.Assembly != typeof(AuthorizationMiddlewareResultHandler).Assembly).ToList();
        var other = notAspNetCore.FirstOrDefault(descriptor => descriptor.ImplementationType != typeof(ForbiddenRequestLogging)) ?? notAspNetCore.FirstOrDefault();
        if (!onlyTheHostWrapper && other is not null)
        {
            throw new InvalidOperationException(
                $"{nameof(IAuthorizationMiddlewareResultHandler)} is registered as {Describe(other)}, neither ASP.NET Core's nor only the host's "
                + $"{nameof(ForbiddenRequestLogging)}, and is refused outside the '{TestingEnvironment}' environment.");
        }
    }

    // The last registration is the one components get; the one AddRazorComponents made before it is shadowed, and nothing else may be there.
    private static void ThrowIfStateProviderReplaced(IServiceCollection registrations)
    {
        var providers = Registered(registrations, typeof(AuthenticationStateProvider)).ToList();
        var other = providers.FirstOrDefault(descriptor =>
            descriptor.ImplementationType != typeof(SessionAuthenticationStateProvider) && descriptor.ImplementationType != typeof(ServerAuthenticationStateProvider));
        if (other is not null)
        {
            throw new InvalidOperationException(
                $"AuthenticationStateProvider is registered as {Describe(other)}, and is refused outside the '{TestingEnvironment}' environment.");
        }

        if (providers.LastOrDefault()?.ImplementationType != typeof(SessionAuthenticationStateProvider))
        {
            throw new InvalidOperationException(
                $"AuthenticationStateProvider is not registered last as {typeof(SessionAuthenticationStateProvider).FullName}, "
                + $"and is refused outside the '{TestingEnvironment}' environment.");
        }
    }

    private static void ThrowIfDeclaredElsewhere(IServiceCollection registrations, Type service, params Assembly[] allowed)
    {
        foreach (var registration in Registered(registrations, service))
        {
            if (!allowed.Contains(DeclaredBy(registration)))
            {
                throw new InvalidOperationException(
                    $"{service.Name} is registered as {Describe(registration)}, declared outside ASP.NET Core and this host, "
                    + $"and is refused outside the '{TestingEnvironment}' environment.");
            }
        }
    }

    private static IEnumerable<ServiceDescriptor> Registered(IServiceCollection registrations, Type service) =>
        registrations.Where(descriptor => !descriptor.IsKeyedService && descriptor.ServiceType == service);

    // An instance counts as declared nowhere: whoever created it chose its state.
    public static Assembly? DeclaredBy(ServiceDescriptor registration) =>
        registration.IsKeyedService
            ? registration.KeyedImplementationType?.Assembly ?? registration.KeyedImplementationFactory?.Method.Module.Assembly
            : registration.ImplementationType?.Assembly ?? registration.ImplementationFactory?.Method.Module.Assembly;

    public static string Describe(ServiceDescriptor registration) =>
        registration.IsKeyedService
            ? registration.KeyedImplementationType?.FullName ?? registration.KeyedImplementationInstance?.GetType().FullName ?? "a factory"
            : registration.ImplementationType?.FullName ?? registration.ImplementationInstance?.GetType().FullName ?? "a factory";
}
