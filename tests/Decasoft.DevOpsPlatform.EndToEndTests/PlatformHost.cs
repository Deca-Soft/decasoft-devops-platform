using System.Collections.Concurrent;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.WebTests;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Identity.Client;
using Microsoft.Identity.Web;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

/// <summary>
/// The real web host in Development on Kestrel, signing in through <see cref="LocalOidcServer"/> with its own sign-in code;
/// only the stores are in memory and the clock is fake.
/// </summary>
internal sealed class PlatformHost : WebApplicationFactory<Program>
{
    public const string TenantId = "11111111-2222-3333-4444-555555555555";
    public const string ClientId = "66666666-7777-8888-9999-aaaaaaaaaaaa";
    private const string ProviderClientName = "local-oidc";

    private readonly LocalOidcServer _provider;
    private readonly InMemoryInventory _inventory;
    private readonly TimeProvider _time;

    public PlatformHost(LocalOidcServer provider, InMemoryInventory inventory, TimeProvider time)
    {
        _provider = provider;
        _inventory = inventory;
        _time = time;
        Port = EndToEnd.FreeLoopbackPort();
        UseKestrel(kestrel => kestrel.ListenLocalhost(Port, listen => listen.UseHttps()));
    }

    public int Port { get; }

    public Uri Root => new($"https://localhost:{Port}/");

    /// <summary>Calls the web host tried to make to any host but the provider; they fail instead of leaving the machine.</summary>
    public ConcurrentQueue<Uri?> RefusedCalls { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseStaticWebAssets();
        // As in WebTests.WebHostFactory: IdentityModel's static logger keeps the loggers of the last host it saw.
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.UseSetting("ConnectionStrings:platformdb", "Server=unused.invalid;Database=unused;Integrated Security=true");
        builder.UseSetting("Session:RevalidationInterval", "00:00:01");

        // The settings tools/LocalOidc/README.md gives for running the web app against the provider.
        builder.UseSetting("AzureAd:Instance", string.Empty);
        builder.UseSetting("AzureAd:TenantId", string.Empty);
        builder.UseSetting("AzureAd:ClientId", ClientId);
        builder.UseSetting("AzureAd:Authority", _provider.Authority);
        builder.UseSetting("AzureAd:ClientCredentials:0:SourceType", "ClientSecret");
        builder.UseSetting("AzureAd:ClientCredentials:0:ClientSecret", "local-oidc");

        builder.ConfigureTestServices(services =>
        {
            RemoveInventorySyncJob(services);
            _inventory.ReplaceRepositories(services);
            services.RemoveAll<IUserRepository>();
            services.AddSingleton<IUserRepository>(new InMemoryUserRepository());
            services.RemoveAll<TimeProvider>();
            services.AddSingleton(_time);

            services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
                options.BackchannelHttpHandler = CreateProviderHandler());
            services.Configure<AadIssuerValidatorOptions>(options => options.HttpClientName = ProviderClientName);
            services.AddHttpClient(ProviderClientName).ConfigurePrimaryHttpMessageHandler(CreateProviderHandler);
            services.AddSingleton<IMsalHttpClientFactory>(new MsalHttpClientFactory(new HttpClient(CreateProviderHandler())));
        });
    }

    private static void RemoveInventorySyncJob(IServiceCollection services)
    {
        var job = services.Single(descriptor =>
            descriptor.ServiceType == typeof(IHostedService)
            && descriptor.ImplementationFactory?.Method.ReturnType.Name == "InventorySyncJob");
        services.Remove(job);
    }

    // The provider is on Kestrel, so the backchannel is real loopback https checked against the trusted development certificate.
    private ProviderOnlyHandler CreateProviderHandler() =>
        new(_provider.Root, RefusedCalls) { InnerHandler = new SocketsHttpHandler() };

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
