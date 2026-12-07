using System.Collections.Concurrent;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Changes;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.UnitTests.Inventory;
using Decasoft.DevOpsPlatform.WebTests;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Identity.Web;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

internal sealed class PlatformHost : WebApplicationFactory<Program>
{
    public const string TenantId = "11111111-2222-3333-4444-555555555555";
    public const string ClientId = "66666666-7777-8888-9999-aaaaaaaaaaaa";
    private const string ProviderClientName = "local-oidc";

    private readonly LocalOidcServer _provider;
    private readonly InMemoryInventory _inventory;
    private readonly TimeProvider _time;
    private readonly IReadOnlyDictionary<string, string> _settings;
    private readonly Action<IServiceCollection>? _configureServices;
    private readonly IPreviewService? _previews;

    /// <param name="configureServices">Runs last. When set, the inventory sync job stays, so it must replace what the job reaches.</param>
    /// <param name="previews">The what-if the preview job calls; <see cref="Azure"/>, which refuses every call, when null.</param>
    public PlatformHost(
        LocalOidcServer provider,
        InMemoryInventory inventory,
        TimeProvider time,
        IReadOnlyDictionary<string, string>? settings = null,
        Action<IServiceCollection>? configureServices = null,
        IPreviewService? previews = null)
    {
        _provider = provider;
        _inventory = inventory;
        _time = time;
        _settings = settings ?? new Dictionary<string, string>();
        _configureServices = configureServices;
        _previews = previews;
        Requests = new InMemoryRequests(inventory.Projects, time);
        Port = EndToEnd.FreeLoopbackPort();
        UseKestrel(kestrel => kestrel.ListenLocalhost(Port, listen => listen.UseHttps()));
    }

    public int Port { get; }

    public Uri Root => new($"https://localhost:{Port}/");

    /// <summary>Calls the web host tried to make to any host but the provider; they fail instead of leaving the machine.</summary>
    public ConcurrentQueue<Uri?> RefusedCalls { get; } = new();

    /// <summary>Calls let through to the provider: proof the backchannel clients go through the handler at all.</summary>
    public ConcurrentQueue<Uri> ProviderCalls { get; } = new();

    public RefusedAzure Azure { get; } = new();

    /// <summary>The change requests and preview runs the request pages read and write.</summary>
    public InMemoryRequests Requests { get; }

    public DirectoryPeople People { get; } = new();

    public ReadableScopes Scopes { get; } = new();

    /// <summary>Empty when the host stayed on this machine: no call outside the provider and none to an Azure port.</summary>
    public string Leaks() =>
        string.Join(Environment.NewLine, RefusedCalls.Select(uri => "HTTP call refused: " + uri).Concat(Azure.Calls.Select(port => "Azure port called: " + port)));

    /// <summary>Settings that would let the host reach Azure or a telemetry collector, whatever the machine's environment says.</summary>
    public string UnsafeSettings()
    {
        var configuration = Services.GetRequiredService<IConfiguration>();
        var unsafeSettings = new List<string>();
        if (configuration["Azure:Credential"] != "None")
        {
            unsafeSettings.Add("Azure:Credential is '" + configuration["Azure:Credential"] + "', not None");
        }

        if (!string.IsNullOrEmpty(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            unsafeSettings.Add("OTEL_EXPORTER_OTLP_ENDPOINT is set");
        }

        return string.Join(Environment.NewLine, unsafeSettings);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseStaticWebAssets();
        // As in WebTests.WebHostFactory: IdentityModel's static logger keeps the loggers of the last host it saw.
        builder.ConfigureLogging(logging => logging.ClearProviders());
        // Port 1 on loopback refuses at once: a stray database call fails here instead of looking up a name on the network.
        builder.UseSetting("ConnectionStrings:platformdb", "Server=tcp:127.0.0.1,1;Database=unused;Integrated Security=true;Connect Timeout=1");
        builder.UseSetting("Azure:Credential", "None");
        builder.UseSetting("OTEL_EXPORTER_OTLP_ENDPOINT", string.Empty);
        builder.UseSetting("Session:RevalidationInterval", "00:00:01");

        // The settings tools/LocalOidc/README.md gives for running the web app against the provider.
        builder.UseSetting("AzureAd:Instance", string.Empty);
        builder.UseSetting("AzureAd:TenantId", string.Empty);
        builder.UseSetting("AzureAd:ClientId", ClientId);
        builder.UseSetting("AzureAd:Authority", _provider.Authority);
        builder.UseSetting("AzureAd:ClientCredentials:0:SourceType", "ClientSecret");
        builder.UseSetting("AzureAd:ClientCredentials:0:ClientSecret", "local-oidc");
        foreach (var (key, value) in _settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            if (_configureServices is null)
            {
                RemoveInventorySyncJob(services);
            }

            _inventory.ReplaceRepositories(services);
            // An Admin's approval runs in a transaction; the in-memory lists need no database for it.
            InMemoryInventory.ReplaceUnitOfWork(services);
            Requests.ReplaceRepositories(services);
            // The preview job takes a lease each pass; the in-memory one keeps it off the absent database.
            services.RemoveAll<JobLeases>();
            services.AddSingleton(sp => TestLeases.For(sp.GetRequiredService<TimeProvider>()));
            services.RemoveAll<IUserRepository>();
            services.AddSingleton<IUserRepository>(new InMemoryUserRepository());
            services.RemoveAll<TimeProvider>();
            services.AddSingleton(_time);
            services.RemoveAll<IInventoryReader>();
            services.RemoveAll<IChangeFeed>();
            services.RemoveAll<IPreviewService>();
            services.AddSingleton<IInventoryReader>(Azure);
            services.AddSingleton<IChangeFeed>(Azure);
            services.AddSingleton(_previews ?? Azure);
            services.RemoveAll<IEntraPeopleSearch>();
            services.AddSingleton<IEntraPeopleSearch>(People);
            services.RemoveAll<IAzureScopeDirectory>();
            services.AddSingleton<IAzureScopeDirectory>(Scopes);

            services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
                options.BackchannelHttpHandler = CreateProviderHandler());
            // Without a name the issuer check uses IdentityModel's own HttpClient instead of the factory.
            services.Configure<AadIssuerValidatorOptions>(options => options.HttpClientName = ProviderClientName);
            // Only the network under the factory clients: MSAL keeps the web host's own IMsalHttpClientFactory and its handlers.
            services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(CreateProviderHandler));
            _configureServices?.Invoke(services);
        });
    }

    // As in WebTests.WebHostFactory: no file watcher on appsettings, which Linux caps per user.
    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection([new("hostBuilder:reloadConfigOnChange", "false")]));
        return base.CreateHost(builder);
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
        new(_provider.Root, RefusedCalls, ProviderCalls) { InnerHandler = new SocketsHttpHandler() };

    private sealed class ProviderOnlyHandler(Uri root, ConcurrentQueue<Uri?> refusedCalls, ConcurrentQueue<Uri> providerCalls) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri is { } uri && uri.Authority == root.Authority)
            {
                providerCalls.Enqueue(uri);
                return base.SendAsync(request, cancellationToken);
            }

            refusedCalls.Enqueue(request.RequestUri);
            throw new HttpRequestException($"The web host called {request.RequestUri} instead of the local provider.");
        }
    }
}
