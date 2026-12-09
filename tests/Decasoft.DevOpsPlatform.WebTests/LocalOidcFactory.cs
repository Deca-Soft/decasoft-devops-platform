using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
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

    public ConcurrentQueue<HttpMethod> TokenRequests { get; } = new();

    /// <summary>Held after the provider answered the token request, so the code is already redeemed when the answer arrives.</summary>
    public TimeSpan TokenResponseDelay { get; init; }

    public bool TokenEndpointUnavailable { get; init; }

    /// <summary>ID tokens without <c>auth_time</c>, as from a registration that doesn't ask for the optional claim.</summary>
    public bool OmitAuthTime { get; init; }

    // Only the network under the factory clients is replaced: MSAL keeps the IMsalHttpClientFactory the web host registers,
    // with whatever handlers the host puts on top of it.
    public void ConfigureServices(IServiceCollection services)
    {
        services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
            options.BackchannelHttpHandler = CreateHandler());
        // Without a name the issuer check uses IdentityModel's own HttpClient instead of the factory.
        services.Configure<AadIssuerValidatorOptions>(options => options.HttpClientName = HttpClientName);
        services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(CreateHandler));
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.UseSetting("LocalOidc:TenantId", WebHostFactory.TenantId);
        builder.UseSetting("LocalOidc:ClientId", WebHostFactory.ClientId);
        if (OmitAuthTime)
        {
            builder.UseSetting("LocalOidc:OmitAuthTime", "true");
        }

        if (timeProvider is not null)
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(timeProvider);
                services.AddKeyedSingleton("authentication", timeProvider);
            });
        }
    }

    // Program refuses to start outside Development before any host exists to dispose, so its appsettings must not be watched.
    protected override IHost CreateHost(IHostBuilder builder) => base.CreateHost(NoConfigFileWatch.On(builder));

    private ProviderOnlyHandler CreateHandler() => new(this) { InnerHandler = Server.CreateHandler() };

    private sealed class ProviderOnlyHandler(LocalOidcFactory provider) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.Authority != new Uri(provider.Root).Authority)
            {
                provider.RefusedCalls.Enqueue(request.RequestUri);
                throw new HttpRequestException($"The web host called {request.RequestUri} instead of the local provider.");
            }

            if (request.RequestUri.AbsolutePath != TenantPath + "/oauth2/v2.0/token")
            {
                return await base.SendAsync(request, cancellationToken);
            }

            provider.TokenRequests.Enqueue(request.Method);
            if (provider.TokenEndpointUnavailable)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = request };
            }

            var response = await base.SendAsync(request, cancellationToken);
            try
            {
                await Task.Delay(provider.TokenResponseDelay, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                response.Dispose();
                throw;
            }

            return response;
        }
    }
}
