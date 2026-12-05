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
    bool useCookieSignIn = false,
    IReadOnlyList<string>? testRoles = null,
    Action<IDictionary<string, string>>? editAzureAd = null,
    LocalEntra? localEntra = null) : WebApplicationFactory<Program>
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

        var azureAd = new Dictionary<string, string>
        {
            ["AzureAd:Instance"] = LoginHost,
            ["AzureAd:TenantId"] = TenantId,
            ["AzureAd:ClientId"] = ClientId,
            ["AzureAd:CallbackPath"] = "/signin-oidc",
            ["AzureAd:SignedOutCallbackPath"] = "/signout-callback-oidc",
            ["AzureAd:ClientCredentials:0:SourceType"] = "StoreWithDistinguishedName",
            ["AzureAd:ClientCredentials:0:CertificateStorePath"] = "CurrentUser/My",
            ["AzureAd:ClientCredentials:0:CertificateDistinguishedName"] = "CN=DevopsApp-local-dev",
        };
        editAzureAd?.Invoke(azureAd);
        foreach (var (key, value) in azureAd)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            RemoveInventorySyncJob(services);
            services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, UseStaticEntraMetadata);

            if (useTestAuthentication)
            {
                services.AddTestAuthentication(testRoles);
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

    private void UseStaticEntraMetadata(OpenIdConnectOptions options)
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

        if (localEntra is not null)
        {
            configuration.SigningKeys.Add(localEntra.SigningKey);
            // The Entra issuer validator reads the issuer from live metadata; the local issuer is pinned instead.
            options.TokenValidationParameters.IssuerValidator = null;
            options.TokenValidationParameters.ValidIssuer = LocalEntra.Issuer;
            // Stands in for MSAL's code redemption at Entra's token endpoint; everything after it is the real handler.
            options.Events.OnAuthorizationCodeReceived = context =>
            {
                context.HandleCodeRedemption(new OpenIdConnectMessage { IdToken = localEntra.CreateIdToken() });
                return Task.CompletedTask;
            };
        }
    }
}
