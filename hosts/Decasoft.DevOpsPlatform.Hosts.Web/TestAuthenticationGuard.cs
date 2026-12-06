using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization.Policy;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

internal static class TestAuthenticationGuard
{
    private const string TestingEnvironment = "Testing";

    private static readonly Type[] SignInHandlers = [typeof(OpenIdConnectHandler), typeof(CookieAuthenticationHandler)];

    private static readonly (Type Service, Type Framework)[] SignInServices =
    [
        (typeof(IAuthenticationSchemeProvider), typeof(AuthenticationSchemeProvider)),
        (typeof(IAuthenticationHandlerProvider), typeof(AuthenticationHandlerProvider)),
        (typeof(IAuthenticationService), typeof(AuthenticationService)),
        (typeof(IPolicyEvaluator), typeof(PolicyEvaluator)),
    ];

    // Reads registrations instead of resolving: the authentication service and handler provider are scoped, and only the operation runners open scopes (docs/17).
    public static async Task ThrowIfTestSchemeOutsideTestingAsync(IServiceProvider services, IServiceCollection registrations, IHostEnvironment environment)
    {
        if (environment.IsEnvironment(TestingEnvironment))
        {
            return;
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

        var schemes = await services.GetRequiredService<IAuthenticationSchemeProvider>().GetAllSchemesAsync();
        var otherScheme = schemes.FirstOrDefault(scheme => !SignInHandlers.Contains(scheme.HandlerType));
        if (otherScheme is not null)
        {
            throw new InvalidOperationException(
                $"Authentication scheme '{otherScheme.Name}' comes from a test assembly or another handler this host does not sign in with "
                + $"({otherScheme.HandlerType.FullName}), and is refused outside the '{TestingEnvironment}' environment.");
        }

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
    }

    private static string Describe(ServiceDescriptor registration) =>
        registration.ImplementationType?.FullName ?? registration.ImplementationInstance?.GetType().FullName ?? "a factory";
}
