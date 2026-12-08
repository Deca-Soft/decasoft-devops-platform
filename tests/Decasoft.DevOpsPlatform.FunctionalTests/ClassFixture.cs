using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.FunctionalTests;

/// <summary>
/// One database, provider and web host per test class: the preview job of a host shared by every class would keep one lease
/// owner, and the fake clock stands still, so a page's own timers never stand in for a pushed event.
/// </summary>
internal sealed class ClassFixture : IAsyncDisposable
{
    private (int Refused, int Azure) _leaksSeen;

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

    /// <param name="configureHost">Runs last on the web host; only <see cref="StartupRefusalTests"/> use it.</param>
    /// <exception cref="InvalidOperationException">The host could reach outside this machine, or tried to while it started.</exception>
    public static async Task<ClassFixture> StartAsync(CancellationToken cancellationToken, Action<IWebHostBuilder>? configureHost = null)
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
            host = new FunctionalHost(provider, database, clock, configureHost);
            host.StartServer();
            var fixture = new ClassFixture(database, provider, host, clock);
            var unsafeSettings = host.UnsafeSettings();
            if (unsafeSettings.Length > 0)
            {
                throw new InvalidOperationException("The functional test host could reach outside this machine:" + Environment.NewLine + unsafeSettings);
            }

            var startLeaks = fixture.TakeLeaks();
            return startLeaks.Length == 0
                ? fixture
                : throw new InvalidOperationException("The functional test host tried to leave this machine while it started:" + Environment.NewLine + startLeaks);
        }
        catch
        {
            await StopAsync(host, provider, database);
            throw;
        }
    }

    /// <summary>The calls refused since the last look: one between two tests counts against the next, one after the last against the class's cleanup.</summary>
    public string TakeLeaks()
    {
        (var leaks, _leaksSeen) = Host.Boundary.LeaksAfter(_leaksSeen);
        return leaks;
    }

    /// <exception cref="InvalidOperationException">The host tried to leave this machine after the class's last test or while it stopped.</exception>
    public async ValueTask DisposeAsync()
    {
        await StopAsync(Host, Provider, Database);
        var leaks = TakeLeaks();
        if (leaks.Length > 0)
        {
            throw new InvalidOperationException("The functional test host tried to leave this machine after the class's last test or while it stopped:" + Environment.NewLine + leaks);
        }
    }

    private static async Task StopAsync(FunctionalHost? host, LocalOidcServer? provider, FunctionalDatabase database)
    {
        try
        {
            if (host is not null)
            {
                await host.DisposeAsync();
            }
        }
        finally
        {
            try
            {
                if (provider is not null)
                {
                    await provider.DisposeAsync();
                }
            }
            finally
            {
                await FunctionalDatabase.DropAsync(database.ConnectionString);
            }
        }
    }
}
