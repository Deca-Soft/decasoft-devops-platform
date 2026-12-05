using Decasoft.DevOpsPlatform.TestAuth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Decasoft.DevOpsPlatform.WebTests;

internal sealed class WebHostFactory(
    string environment = WebHostFactory.TestingEnvironment,
    bool useTestAuthentication = false,
    bool useCookieSignIn = false) : WebApplicationFactory<Program>
{
    public const string TestingEnvironment = "Testing";
    public const string TenantId = "11111111-2222-3333-4444-555555555555";
    public const string ClientId = "66666666-7777-8888-9999-aaaaaaaaaaaa";
    public const string LoginHost = "https://login.microsoftonline.com/";

    public HttpClient CreateHttpsClient() => CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri("https://localhost"),
    });

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.UseStaticWebAssets();
        builder.UseSetting("ConnectionStrings:platformdb", "Server=unused.invalid;Database=unused;Integrated Security=true");
        builder.UseSetting("AzureAd:Instance", LoginHost);
        builder.UseSetting("AzureAd:TenantId", TenantId);
        builder.UseSetting("AzureAd:ClientId", ClientId);
        builder.UseSetting("AzureAd:CallbackPath", "/signin-oidc");
        builder.UseSetting("AzureAd:SignedOutCallbackPath", "/signout-callback-oidc");

        builder.ConfigureTestServices(services =>
        {
            RemoveInventorySyncJob(services);
            services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, UseStaticEntraMetadata);

            if (useTestAuthentication)
            {
                services.AddTestAuthentication();
            }

            if (useCookieSignIn)
            {
                services.AddTransient<IStartupFilter, CookieSignInStartupFilter>();
            }
        });
    }

    private static void RemoveInventorySyncJob(IServiceCollection services)
    {
        var job = services.Single(descriptor =>
            descriptor.ServiceType == typeof(IHostedService)
            && descriptor.ImplementationFactory?.Method.ReturnType.Name == "InventorySyncJob");
        services.Remove(job);
    }

    private static void UseStaticEntraMetadata(OpenIdConnectOptions options)
    {
        var authority = options.Authority!.TrimEnd('/');
        Assert.EndsWith("/v2.0", authority);
        var root = authority[..^"/v2.0".Length];
        var configuration = new OpenIdConnectConfiguration
        {
            Issuer = authority,
            AuthorizationEndpoint = root + "/oauth2/v2.0/authorize",
            TokenEndpoint = root + "/oauth2/v2.0/token",
            EndSessionEndpoint = root + "/oauth2/v2.0/logout",
        };
        options.Configuration = configuration;
        options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
    }
}
