using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Web;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

internal static class SignInSchemeOptionsGuard
{
    private const string TestingEnvironment = TestAuthenticationGuard.TestingEnvironment;

    // The purposes CookieAuthenticationHandler's own options setup protects tickets with.
    private const string CookieTicketPurpose = "Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationMiddleware";

    // Where the sign-in events' default handlers, Microsoft.Identity.Web's and PlatformSignIn's are declared.
    private static readonly Assembly[] SignInEventCode =
    [
        typeof(RemoteAuthenticationEvents).Assembly,
        typeof(CookieAuthenticationEvents).Assembly,
        typeof(OpenIdConnectEvents).Assembly,
        typeof(JwtBearerEvents).Assembly,
        typeof(MicrosoftIdentityWebAppAuthenticationBuilder).Assembly,
        typeof(TestAuthenticationGuard).Assembly,
    ];

    public static void ThrowIfReplaced(IServiceProvider services, IEnumerable<AuthenticationScheme> schemes)
    {
        var protection = services.GetRequiredService<IDataProtectionProvider>();
        foreach (var scheme in schemes)
        {
            if (scheme.HandlerType == typeof(CookieAuthenticationHandler))
            {
                ThrowIfCookieReplaced(scheme, services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme.Name), protection);
            }
            else if (scheme.HandlerType == typeof(JwtBearerHandler))
            {
                // JwtBearerOptions has no protection provider; a Forward* setting would hand the scheme's calls to the cookie instead.
                var options = services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(scheme.Name);
                ThrowIfForwarded(scheme, options);
                ThrowIfEventsReplaced(scheme, options.EventsType, options.Events, typeof(JwtBearerEvents));
            }
            else
            {
                var options = services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(scheme.Name);
                ThrowIfNotFrom(scheme, "DataProtectionProvider", ReferenceEquals(options.DataProtectionProvider, protection), options.DataProtectionProvider);
                ThrowIfEventsReplaced(scheme, options.EventsType, options.Events, typeof(OpenIdConnectEvents));
            }
        }
    }

    private static void ThrowIfForwarded(AuthenticationScheme scheme, AuthenticationSchemeOptions options)
    {
        var forwards = new (string Setting, object? Value)[]
        {
            (nameof(options.ForwardDefault), options.ForwardDefault),
            (nameof(options.ForwardAuthenticate), options.ForwardAuthenticate),
            (nameof(options.ForwardChallenge), options.ForwardChallenge),
            (nameof(options.ForwardForbid), options.ForwardForbid),
            (nameof(options.ForwardSignIn), options.ForwardSignIn),
            (nameof(options.ForwardSignOut), options.ForwardSignOut),
            (nameof(options.ForwardDefaultSelector), options.ForwardDefaultSelector),
        };
        foreach (var (setting, _) in forwards.Where(forward => forward.Value is not null))
        {
            throw new InvalidOperationException(
                $"Authentication scheme '{scheme.Name}' has {setting} set, and is refused outside the '{TestingEnvironment}' environment.");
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
}
