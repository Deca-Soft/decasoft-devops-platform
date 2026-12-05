using Microsoft.AspNetCore.Authentication;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

internal static class TestAuthenticationGuard
{
    private const string TestAuthAssemblySuffix = ".TestAuth";
    private const string TestingEnvironment = "Testing";

    public static async Task ThrowIfTestSchemeOutsideTestingAsync(IServiceProvider services, IHostEnvironment environment)
    {
        if (environment.IsEnvironment(TestingEnvironment))
        {
            return;
        }

        var schemes = await services.GetRequiredService<IAuthenticationSchemeProvider>().GetAllSchemesAsync();
        var testScheme = schemes.FirstOrDefault(scheme =>
            scheme.HandlerType.Assembly.GetName().Name?.EndsWith(TestAuthAssemblySuffix, StringComparison.OrdinalIgnoreCase) == true);
        if (testScheme is not null)
        {
            throw new InvalidOperationException(
                $"Authentication scheme '{testScheme.Name}' comes from a test assembly and is refused outside the '{TestingEnvironment}' environment.");
        }
    }
}
