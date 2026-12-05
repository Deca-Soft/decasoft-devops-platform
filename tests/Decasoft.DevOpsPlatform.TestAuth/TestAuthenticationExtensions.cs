using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.TestAuth;

public static class TestAuthenticationExtensions
{
    public static IServiceCollection AddTestAuthentication(this IServiceCollection services, IReadOnlyList<string>? roles = null)
    {
        services.AddAuthentication()
            .AddScheme<TestAuthenticationOptions, TestAuthenticationHandler>(
                TestAuthenticationHandler.SchemeName,
                options => options.Roles = roles ?? [TestAuthenticationHandler.DefaultRole]);
        services.Configure<AuthenticationOptions>(options => options.DefaultAuthenticateScheme = TestAuthenticationHandler.SchemeName);
        return services;
    }
}
