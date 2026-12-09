using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Changes;
using Decasoft.DevOpsPlatform.Application.Azure.Executions;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Azure.Names;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Azure.Verifications;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.WebTests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.FunctionalTests;

/// <summary>
/// The web host as it runs, on the class's own database through the Persistence registrations, with fakes only at the edges:
/// the scripted what-if, refused inventory and change feed, the provider's people and a fixed scope list.
/// </summary>
internal sealed class FunctionalHost : WebApplicationFactory<Program>
{
    private readonly LocalOidcServer _provider;
    private readonly FunctionalDatabase _database;
    private readonly TimeProvider _time;
    private readonly Action<IWebHostBuilder>? _configureHost;

    /// <param name="configureHost">Runs last; only <see cref="StartupRefusalTests"/> use it, to show a wrong host fails at start.</param>
    public FunctionalHost(LocalOidcServer provider, FunctionalDatabase database, TimeProvider time, Action<IWebHostBuilder>? configureHost = null)
    {
        _provider = provider;
        _database = database;
        _time = time;
        _configureHost = configureHost;
        Port = LoopbackPorts.Free();
        UseKestrel(kestrel => kestrel.ListenLocalhost(Port, listen => listen.UseHttps()));
    }

    public int Port { get; }

    public Uri Root => new($"https://localhost:{Port}/");

    public LeakCheck Boundary { get; } = new();

    public ScriptedPreviews Previews { get; } = new();

    public string UnsafeSettings() => LeakCheck.UnsafeSettings(Services.GetRequiredService<IConfiguration>());

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseStaticWebAssets();
        // As in WebTests.WebHostFactory: IdentityModel's static logger keeps the loggers of the last host it saw.
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.UseSetting("ConnectionStrings:platformdb", _database.ConnectionString);
        builder.UseSetting("Azure:Credential", "None");
        builder.UseSetting("OTEL_EXPORTER_OTLP_ENDPOINT", string.Empty);
        builder.UseSetting("Session:RevalidationInterval", "00:00:01");
        _provider.UseForSignIn(builder);

        builder.ConfigureTestServices(services =>
        {
            RemoveInventorySyncJob(services);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton(_time);
            services.RemoveAll<IInventoryReader>();
            services.RemoveAll<IChangeFeed>();
            services.RemoveAll<IPreviewService>();
            services.AddSingleton<IInventoryReader>(Boundary.Azure);
            services.AddSingleton<IChangeFeed>(Boundary.Azure);
            services.RemoveAll<IDeploymentExecutor>();
            services.AddSingleton<IDeploymentExecutor>(Boundary.Azure);
            services.AddSingleton<IPreviewService>(Previews);
            services.RemoveAll<IRunVerificationReader>();
            services.AddSingleton<IRunVerificationReader>(Previews);
            services.RemoveAll<IAzureNameCheck>();
            services.AddSingleton<IAzureNameCheck>(Previews);
            services.RemoveAll<IEntraPeopleSearch>();
            services.AddSingleton<IEntraPeopleSearch, LocalOidcPeople>();
            services.RemoveAll<IAzureScopeDirectory>();
            services.AddSingleton<IAzureScopeDirectory, FixedScopes>();
            Boundary.KeepBackchannelOnProvider(services, _provider.Root);
            services.Insert(0, ServiceDescriptor.Singleton<IHostedService>(sp => new StartupChecks.Guard(sp, services, _database.Name)));
        });

        _configureHost?.Invoke(builder);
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
