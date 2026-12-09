using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Changes;
using Decasoft.DevOpsPlatform.Application.Azure.Executions;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Azure.Names;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Azure.Verifications;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.UnitTests.Inventory;
using Decasoft.DevOpsPlatform.WebTests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

internal sealed class PlatformHost : WebApplicationFactory<Program>
{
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
        Port = LoopbackPorts.Free();
        UseKestrel(kestrel => kestrel.ListenLocalhost(Port, listen => listen.UseHttps()));
    }

    public int Port { get; }

    public Uri Root => new($"https://localhost:{Port}/");

    public LeakCheck Boundary { get; } = new();

    public RefusedAzure Azure => Boundary.Azure;

    /// <summary>The change requests and preview runs the request pages read and write.</summary>
    public InMemoryRequests Requests { get; }

    /// <summary>The platform settings the Settings page and Run read: none stored, so execution starts off.</summary>
    public InMemorySettings Settings { get; } = new();

    /// <summary>Stands in for the platform's deployment: records each bundle Run deploys, and never reaches Azure.</summary>
    public RecordingExecutor Executor { get; } = new();

    public DirectoryPeople People { get; } = new();

    public ReadableScopes Scopes { get; } = new();

    public string Leaks() => Boundary.Leaks();

    public string UnsafeSettings() => LeakCheck.UnsafeSettings(Services.GetRequiredService<IConfiguration>());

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
        _provider.UseForSignIn(builder);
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

            // Nothing here stores a conversation, and its retention would only fail to reach the absent database.
            services.Remove(services.Single(descriptor => descriptor.ServiceType == typeof(IHostedService) && descriptor.ImplementationType?.Name == "TranscriptRetentionJob"));
            _inventory.ReplaceRepositories(services);
            // An Admin's approval runs in a transaction; the in-memory lists need no database for it.
            InMemoryInventory.ReplaceUnitOfWork(services);
            Requests.ReplaceRepositories(services);
            Settings.ReplaceRepository(services);
            services.RemoveAll<IDeploymentExecutor>();
            services.AddSingleton<IDeploymentExecutor>(Executor);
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
            services.RemoveAll<IRunVerificationReader>();
            services.AddSingleton(_previews as IRunVerificationReader ?? Azure);
            services.RemoveAll<IAzureNameCheck>();
            services.AddSingleton<IAzureNameCheck>(_previews as IAzureNameCheck ?? Azure);
            services.RemoveAll<IEntraPeopleSearch>();
            services.AddSingleton<IEntraPeopleSearch>(People);
            services.RemoveAll<IAzureScopeDirectory>();
            services.AddSingleton<IAzureScopeDirectory>(Scopes);

            Boundary.KeepBackchannelOnProvider(services, _provider.Root);
            _configureServices?.Invoke(services);
        });
    }

    protected override IHost CreateHost(IHostBuilder builder) => base.CreateHost(NoConfigFileWatch.On(builder));

    private static void RemoveInventorySyncJob(IServiceCollection services)
    {
        var job = services.Single(descriptor =>
            descriptor.ServiceType == typeof(IHostedService)
            && descriptor.ImplementationFactory?.Method.ReturnType.Name == "InventorySyncJob");
        services.Remove(job);
    }
}
