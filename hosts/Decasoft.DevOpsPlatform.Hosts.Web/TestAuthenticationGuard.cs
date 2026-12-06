using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

internal static class TestAuthenticationGuard
{
    private const string TestingEnvironment = "Testing";

    // Deny by default: any other handler is refused, whatever assembly it comes from.
    private static readonly Type[] SignInHandlers = [typeof(OpenIdConnectHandler), typeof(CookieAuthenticationHandler)];

    public static async Task ThrowIfTestSchemeOutsideTestingAsync(IServiceProvider services, IHostEnvironment environment)
    {
        if (environment.IsEnvironment(TestingEnvironment))
        {
            return;
        }

        var schemes = await services.GetRequiredService<IAuthenticationSchemeProvider>().GetAllSchemesAsync();
        var otherScheme = schemes.FirstOrDefault(scheme => !SignInHandlers.Contains(scheme.HandlerType));
        if (otherScheme is not null)
        {
            throw new InvalidOperationException(
                $"Authentication scheme '{otherScheme.Name}' comes from a test assembly or another handler this host does not sign in with "
                + $"({otherScheme.HandlerType.FullName}), and is refused outside the '{TestingEnvironment}' environment.");
        }
    }
}
