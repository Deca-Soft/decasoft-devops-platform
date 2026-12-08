using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.FunctionalTests;

/// <summary>
/// One database, provider and web host per test class: the preview job of a host shared by every class would keep one lease
/// owner, and the fake clock stands still, so a page's own timers never stand in for a pushed event.
/// </summary>
internal sealed class ClassFixture : IAsyncDisposable
{
    private ClassFixture(FunctionalDatabase database, LocalOidcServer provider, FunctionalHost host, FakeTimeProvider clock)
    {
        Database = database;
        Provider = provider;
        Host = host;
        Clock = clock;
    }

    public FunctionalDatabase Database { get; }

    public LocalOidcServer Provider { get; }

    public FunctionalHost Host { get; }

    public FakeTimeProvider Clock { get; }

    /// <param name="configureServices">Runs last in the host's services; only the local checks that a wrong host fails at start use it.</param>
    public static async Task<ClassFixture> StartAsync(CancellationToken cancellationToken, Action<IServiceCollection>? configureServices = null)
    {
        var database = await FunctionalDatabase.CreateAsync(FunctionalRun.Server, cancellationToken);
        LocalOidcServer? provider = null;
        FunctionalHost? host = null;
        try
        {
            provider = new LocalOidcServer();
            provider.StartServer();
            // Starts at the real time: the browser judges cookie expiry by its own clock.
            var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
            host = new FunctionalHost(provider, database, clock, configureServices);
            host.StartServer();
            var unsafeSettings = host.UnsafeSettings();
            return unsafeSettings.Length == 0
                ? new ClassFixture(database, provider, host, clock)
                : throw new InvalidOperationException("The functional test host could reach outside this machine:" + Environment.NewLine + unsafeSettings);
        }
        catch
        {
            await StopAsync(host, provider, database);
            throw;
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync(Host, Provider, Database);

    private static async Task StopAsync(FunctionalHost? host, LocalOidcServer? provider, FunctionalDatabase database)
    {
        if (host is not null)
        {
            await host.DisposeAsync();
        }

        if (provider is not null)
        {
            await provider.DisposeAsync();
        }

        await FunctionalDatabase.DropAsync(database.ConnectionString);
    }
}
