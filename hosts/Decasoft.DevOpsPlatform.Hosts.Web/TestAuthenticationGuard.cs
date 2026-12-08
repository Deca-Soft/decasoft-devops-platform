using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Components.Authorization;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.DataProtection.AuthenticatedEncryption.ConfigurationModel;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Web;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

internal static class TestAuthenticationGuard
{
    private const string TestingEnvironment = "Testing";

    // The purposes CookieAuthenticationHandler's own options setup protects tickets with.
    private const string CookieTicketPurpose = "Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationMiddleware";

    // The only schemes Program.cs signs in with; a second scheme of the same handler would bring its own authority or cookie.
    private static readonly (string Name, Type Handler)[] SignInSchemes =
    [
        (OpenIdConnectDefaults.AuthenticationScheme, typeof(OpenIdConnectHandler)),
        (CookieAuthenticationDefaults.AuthenticationScheme, typeof(CookieAuthenticationHandler)),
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
        (typeof(IAuthorizationHandler), typeof(PassThroughAuthorizationHandler)),
    ];

    private static readonly Assembly Host = typeof(TestAuthenticationGuard).Assembly;

    private static readonly Assembly BlazorServer = typeof(CircuitHandler).Assembly;

    private static readonly Assembly DataProtection = typeof(KeyManagementOptions).Assembly;

    private static readonly Assembly[] DataProtectionServices = [DataProtection, typeof(IDataProtectionProvider).Assembly];

    // Where the sign-in events' default handlers, Microsoft.Identity.Web's and PlatformSignIn's are declared.
    private static readonly Assembly[] SignInEventCode =
    [
        typeof(RemoteAuthenticationEvents).Assembly,
        typeof(CookieAuthenticationEvents).Assembly,
        typeof(OpenIdConnectEvents).Assembly,
        typeof(MicrosoftIdentityWebAppAuthenticationBuilder).Assembly,
        typeof(TestAuthenticationGuard).Assembly,
    ];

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
            foreach (var registration in registrations.Where(descriptor => !descriptor.IsKeyedService && descriptor.ServiceType == service))
            {
                // ASP.NET Core registers an internal subclass of AuthenticationService, so the assembly is compared, not the type.
                if (registration.ImplementationType?.Assembly != framework.Assembly)
                {
                    throw new InvalidOperationException(
                        $"{service.Name} is registered as {Describe(registration)}, not by ASP.NET Core, and is refused outside the '{TestingEnvironment}' environment.");
                }
            }
        }

        ThrowIfResultHandlerReplaced(registrations);
        ThrowIfDataProtectionReplaced(services, registrations);

        var schemes = await services.GetRequiredService<IAuthenticationSchemeProvider>().GetAllSchemesAsync();
        var otherScheme = schemes.FirstOrDefault(scheme => !SignInSchemes.Contains((scheme.Name, scheme.HandlerType)));
        if (otherScheme is not null)
        {
            throw new InvalidOperationException(
                $"Authentication scheme '{otherScheme.Name}' comes from a test assembly or another handler or name this host does not sign in with "
                + $"({otherScheme.HandlerType.FullName}), and is refused outside the '{TestingEnvironment}' environment.");
        }

        ThrowIfStateProviderReplaced(registrations);
        ThrowIfDeclaredElsewhere(registrations, typeof(IHostEnvironmentAuthenticationStateProvider), BlazorServer);
        ThrowIfDeclaredElsewhere(registrations, typeof(CircuitHandler), BlazorServer, Host);
        ThrowIfDeclaredElsewhere(registrations, typeof(ICurrentUser), Host);
        ThrowIfDeclaredElsewhere(registrations, typeof(OperationUser), Host);
        ThrowIfDeclaredElsewhere(registrations, typeof(IJobActor), Host);

        // The handler provider asks DI for the scheme's handler type first, so a registration could swap the handler behind the name.
        foreach (var scheme in schemes)
        {
            foreach (var registration in registrations.Where(descriptor => !descriptor.IsKeyedService && descriptor.ServiceType == scheme.HandlerType))
            {
                if (registration.ImplementationType != scheme.HandlerType)
                {
                    throw new InvalidOperationException(
                        $"Authentication scheme '{scheme.Name}' has its handler registered as {Describe(registration)} instead of {scheme.HandlerType.FullName}, "
                        + $"and is refused outside the '{TestingEnvironment}' environment.");
                }
            }
        }

        var protection = services.GetRequiredService<IDataProtectionProvider>();
        foreach (var scheme in schemes)
        {
            if (scheme.HandlerType == typeof(CookieAuthenticationHandler))
            {
                ThrowIfCookieReplaced(scheme, services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme.Name), protection);
            }
            else
            {
                var options = services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(scheme.Name);
                ThrowIfNotFrom(scheme, "DataProtectionProvider", ReferenceEquals(options.DataProtectionProvider, protection), options.DataProtectionProvider);
                ThrowIfEventsReplaced(scheme, options.EventsType, options.Events, typeof(OpenIdConnectEvents));
            }
        }
    }

    // By exact type, not assembly: the result handler decides what a denied request gets, so a new host type has to be allowed on purpose.
    private static void ThrowIfResultHandlerReplaced(IServiceCollection registrations)
    {
        var handlers = registrations.Where(descriptor => !descriptor.IsKeyedService && descriptor.ServiceType == typeof(IAuthorizationMiddlewareResultHandler)).ToList();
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
        var providers = registrations.Where(descriptor => !descriptor.IsKeyedService && descriptor.ServiceType == typeof(AuthenticationStateProvider)).ToList();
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
        foreach (var registration in registrations.Where(descriptor => !descriptor.IsKeyedService && descriptor.ServiceType == service))
        {
            if (!allowed.Contains(DeclaredBy(registration)))
            {
                throw new InvalidOperationException(
                    $"{service.Name} is registered as {Describe(registration)}, declared outside ASP.NET Core and this host, "
                    + $"and is refused outside the '{TestingEnvironment}' environment.");
            }
        }
    }

    // An instance counts as declared nowhere: whoever created it chose its state.
    private static Assembly? DeclaredBy(ServiceDescriptor registration) =>
        registration.IsKeyedService
            ? registration.KeyedImplementationType?.Assembly ?? registration.KeyedImplementationFactory?.Method.Module.Assembly
            : registration.ImplementationType?.Assembly ?? registration.ImplementationFactory?.Method.Module.Assembly;

    private static void ThrowIfDataProtectionReplaced(IServiceProvider services, IServiceCollection registrations)
    {
        // A factory is accepted only when Data Protection declares it: an instance would carry keys or settings chosen by its caller.
        foreach (var registration in registrations.Where(descriptor => DataProtectionServices.Contains(descriptor.ServiceType.Assembly)))
        {
            if (DeclaredBy(registration) != DataProtection)
            {
                throw new InvalidOperationException(
                    $"{registration.ServiceType.Name} is registered as {Describe(registration)}, not by ASP.NET Core Data Protection, "
                    + $"and is refused outside the '{TestingEnvironment}' environment.");
            }
        }

        var keys = services.GetRequiredService<IOptions<KeyManagementOptions>>().Value;
        ThrowIfNotDataProtection(nameof(KeyManagementOptions.XmlRepository), keys.XmlRepository);
        ThrowIfNotDataProtection(nameof(KeyManagementOptions.XmlEncryptor), keys.XmlEncryptor);
        foreach (var factory in keys.AuthenticatedEncryptorFactories)
        {
            ThrowIfNotDataProtection(nameof(KeyManagementOptions.AuthenticatedEncryptorFactories), factory);
        }

        // The app sets no algorithm, so anything but Data Protection's default would choose how every new key encrypts.
        var defaultAlgorithm = new AuthenticatedEncryptorConfiguration();
        if (keys.AuthenticatedEncryptorConfiguration is not AuthenticatedEncryptorConfiguration algorithm
            || algorithm.GetType() != typeof(AuthenticatedEncryptorConfiguration)
            || algorithm.EncryptionAlgorithm != defaultAlgorithm.EncryptionAlgorithm
            || algorithm.ValidationAlgorithm != defaultAlgorithm.ValidationAlgorithm)
        {
            throw new InvalidOperationException(
                $"KeyManagementOptions.AuthenticatedEncryptorConfiguration is not Data Protection's default "
                + $"({defaultAlgorithm.EncryptionAlgorithm}, {defaultAlgorithm.ValidationAlgorithm}), and is refused outside the '{TestingEnvironment}' environment.");
        }
    }

    private static void ThrowIfNotDataProtection(string setting, object? value)
    {
        if (value is not null && value.GetType().Assembly != DataProtection)
        {
            throw new InvalidOperationException(
                $"KeyManagementOptions.{setting} is {value.GetType().FullName}, not from ASP.NET Core Data Protection, "
                + $"and is refused outside the '{TestingEnvironment}' environment.");
        }
    }

    private static void ThrowIfCookieReplaced(AuthenticationScheme scheme, CookieAuthenticationOptions options, IDataProtectionProvider protection)
    {
        ThrowIfNotFrom(scheme, nameof(options.DataProtectionProvider), ReferenceEquals(options.DataProtectionProvider, protection), options.DataProtectionProvider);
        ThrowIfNotFrom(scheme, nameof(options.SessionStore), options.SessionStore is null, options.SessionStore);
        ThrowIfNotFrom(
            scheme,
            nameof(options.TicketDataFormat),
            options.TicketDataFormat.GetType() == typeof(TicketDataFormat) && UsesTheSchemeProtector(scheme, options.TicketDataFormat, protection),
            options.TicketDataFormat);
        ThrowIfEventsReplaced(scheme, options.EventsType, options.Events, typeof(CookieAuthenticationEvents));
        ThrowIfCookieLoosened(scheme, nameof(CookieBuilder.Name), options.Cookie.Name, PlatformSignIn.SessionCookieName);
        ThrowIfCookieLoosened(scheme, nameof(CookieBuilder.Path), options.Cookie.Path, "/");
        ThrowIfCookieLoosened(scheme, nameof(CookieBuilder.Domain), options.Cookie.Domain, null);
        ThrowIfCookieLoosened(scheme, nameof(CookieBuilder.SecurePolicy), options.Cookie.SecurePolicy, CookieSecurePolicy.Always);
        ThrowIfCookieLoosened(scheme, nameof(CookieBuilder.HttpOnly), options.Cookie.HttpOnly, true);
        ThrowIfCookieLoosened(scheme, nameof(CookieBuilder.SameSite), options.Cookie.SameSite, SameSiteMode.Lax);
        // The properties above are what the header should say; the builder's type, its extensions and the manager are what write it.
        ThrowIfNotFrom(scheme, nameof(options.Cookie), options.Cookie.GetType() == typeof(RequestPathBaseCookieBuilder), options.Cookie);
        ThrowIfCookieLoosened(scheme, "Extensions.Count", options.Cookie.Extensions.Count, 0);
        ThrowIfNotFrom(scheme, nameof(options.CookieManager), options.CookieManager?.GetType() == typeof(ChunkingCookieManager), options.CookieManager);
    }

    private static void ThrowIfCookieLoosened<T>(AuthenticationScheme scheme, string setting, T actual, T expected)
    {
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
        {
            throw new InvalidOperationException(
                $"Authentication scheme '{scheme.Name}' has Cookie.{setting} set to {actual?.ToString() ?? "nothing"} instead of {expected?.ToString() ?? "nothing"} "
                + $"as Program.cs sets it, and is refused outside the '{TestingEnvironment}' environment.");
        }
    }

    // The format's protector is private, so the format is checked by what it does: it reads only what the scheme's own protector wrote.
    private static bool UsesTheSchemeProtector(AuthenticationScheme scheme, ISecureDataFormat<AuthenticationTicket> format, IDataProtectionProvider protection)
    {
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity()), scheme.Name);
        var expected = new TicketDataFormat(protection.CreateProtector(CookieTicketPurpose, scheme.Name, "v2"));
        var unprotected = Base64UrlTextEncoder.Encode(TicketSerializer.Default.Serialize(ticket));
        return expected.Unprotect(format.Protect(ticket)) is not null
            && format.Unprotect(expected.Protect(ticket)) is not null
            && format.Unprotect(unprotected) is null;
    }

    private static void ThrowIfEventsReplaced(AuthenticationScheme scheme, Type? eventsType, object events, Type expected)
    {
        ThrowIfNotFrom(scheme, "EventsType", eventsType is null, eventsType);
        ThrowIfNotFrom(scheme, "Events", events.GetType() == expected, events);

        foreach (var property in expected.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property.PropertyType.IsSubclassOf(typeof(Delegate))))
        {
            var foreign = ForeignMethods((Delegate?)property.GetValue(events), new HashSet<object>(ReferenceEqualityComparer.Instance)).FirstOrDefault();
            if (foreign is not null)
            {
                throw new InvalidOperationException(
                    $"Authentication scheme '{scheme.Name}' runs {foreign.DeclaringType?.FullName}.{foreign.Name} on {property.Name}, "
                    + $"code from outside ASP.NET Core, Microsoft.Identity.Web and this host, and is refused outside the '{TestingEnvironment}' environment.");
            }
        }
    }

    // Handlers wrap the one set before them in a closure, so what runs includes every delegate those closures captured.
    private static IEnumerable<MethodInfo> ForeignMethods(Delegate? handler, HashSet<object> seen)
    {
        if (handler is null || !seen.Add(handler))
        {
            yield break;
        }

        foreach (var single in handler.GetInvocationList())
        {
            if (!SignInEventCode.Contains(single.Method.Module.Assembly))
            {
                yield return single.Method;
            }

            foreach (var method in single.Target is Delegate bound ? ForeignMethods(bound, seen) : CapturedForeignMethods(single.Target, seen))
            {
                yield return method;
            }
        }
    }

    private static IEnumerable<MethodInfo> CapturedForeignMethods(object? target, HashSet<object> seen)
    {
        if (target is null || !seen.Add(target))
        {
            yield break;
        }

        foreach (var field in target.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            IEnumerable<MethodInfo> captured = field.GetValue(target) switch
            {
                Delegate inner => ForeignMethods(inner, seen),
                { } closure when closure.GetType().IsDefined(typeof(CompilerGeneratedAttribute)) => CapturedForeignMethods(closure, seen),
                _ => [],
            };
            foreach (var method in captured)
            {
                yield return method;
            }
        }
    }

    private static void ThrowIfNotFrom(AuthenticationScheme scheme, string setting, bool expected, object? actual)
    {
        if (!expected)
        {
            throw new InvalidOperationException(
                $"Authentication scheme '{scheme.Name}' has {setting} set to {(actual as Type ?? actual?.GetType())?.FullName ?? "nothing"} "
                + $"instead of what ASP.NET Core sets up, and is refused outside the '{TestingEnvironment}' environment.");
        }
    }

    private static string Describe(ServiceDescriptor registration) =>
        registration.IsKeyedService
            ? registration.KeyedImplementationType?.FullName ?? registration.KeyedImplementationInstance?.GetType().FullName ?? "a factory"
            : registration.ImplementationType?.FullName ?? registration.ImplementationInstance?.GetType().FullName ?? "a factory";
}
