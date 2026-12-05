using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Identity.Client;
using Microsoft.Identity.Web;

namespace Decasoft.DevOpsPlatform.WebTests;

internal sealed class LocalOidcFactory(string environment = "Development", TimeProvider? timeProvider = null)
    : WebApplicationFactory<Tools.LocalOidc.Program>, ISignInAuthority
{
    public const string TenantPath = "/" + WebHostFactory.TenantId;
    private const string HttpClientName = "local-oidc";

    private static int s_nextPort = 7190;

    // A port of its own per provider: IdentityModel caches each authority's issuer validator, with its HTTP client, process-wide.
    public string Root { get; } = $"https://localhost:{Interlocked.Increment(ref s_nextPort)}/";

    public string TenantRoot => Root.TrimEnd('/') + TenantPath;

    public string Authority => TenantRoot + "/v2.0";

    /// <summary>Calls the web host tried to make to any host but the provider; they fail instead of leaving the machine.</summary>
    public ConcurrentQueue<Uri?> RefusedCalls { get; } = new();

    public HttpClient CreateProviderClient() => CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri(Root),
    });

    // The settings the provider's README gives; the provider accepts any client secret.
    public void EditAzureAd(IDictionary<string, string> azureAd)
    {
        azureAd["AzureAd:Instance"] = string.Empty;
        azureAd["AzureAd:TenantId"] = string.Empty;
        azureAd["AzureAd:Authority"] = Authority;
        azureAd["AzureAd:ClientCredentials:0:SourceType"] = "ClientSecret";
        azureAd["AzureAd:ClientCredentials:0:ClientSecret"] = "local-oidc";
    }

    // The three clients that reach the authority in a sign-in: metadata and keys, the issuer check, MSAL's code redemption.
    public void ConfigureServices(IServiceCollection services)
    {
        services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
            options.BackchannelHttpHandler = CreateHandler());
        services.Configure<AadIssuerValidatorOptions>(options => options.HttpClientName = HttpClientName);
        services.AddHttpClient(HttpClientName).ConfigurePrimaryHttpMessageHandler(CreateHandler);
        services.AddSingleton<IMsalHttpClientFactory>(new MsalHttpClientFactory(new HttpClient(CreateHandler())));
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.UseSetting("LocalOidc:TenantId", WebHostFactory.TenantId);
        builder.UseSetting("LocalOidc:ClientId", WebHostFactory.ClientId);
        if (timeProvider is not null)
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(timeProvider);
            });
        }
    }

    private ProviderOnlyHandler CreateHandler() => new(new Uri(Root), RefusedCalls) { InnerHandler = Server.CreateHandler() };

    private sealed class ProviderOnlyHandler(Uri root, ConcurrentQueue<Uri?> refusedCalls) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.Authority == root.Authority)
            {
                return base.SendAsync(request, cancellationToken);
            }

            refusedCalls.Enqueue(request.RequestUri);
            throw new HttpRequestException($"The web host called {request.RequestUri} instead of the local provider.");
        }
    }

    private sealed class MsalHttpClientFactory(HttpClient client) : IMsalHttpClientFactory
    {
        public HttpClient GetHttpClient() => client;
    }
}
