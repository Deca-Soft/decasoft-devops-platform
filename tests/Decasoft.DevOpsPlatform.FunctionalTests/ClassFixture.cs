using System.Runtime.ExceptionServices;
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
            // Starts at the real time: the browser judges cookie expiry by its own clock.
            var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
            provider = new LocalOidcServer(clock);
            provider.StartServer();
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
        catch (Exception failure)
        {
            try
            {
                await StopAsync(host, provider, database);
            }
            catch (Exception stopFailure)
            {
                throw new AggregateException(failure, stopFailure);
            }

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

    /// <summary>Runs every step even after one fails, so a later failure never hides an earlier one.</summary>
    /// <exception cref="AggregateException">More than one step failed: each failure, in the order the steps ran.</exception>
    internal static async Task RunEveryStepAsync(params IReadOnlyList<Func<Task>> steps)
    {
        List<Exception> failures = [];
        foreach (var step in steps)
        {
            try
            {
                await step();
            }
            catch (Exception failure)
            {
                failures.Add(failure);
            }
        }

        if (failures.Count == 1)
        {
            ExceptionDispatchInfo.Throw(failures[0]);
        }

        if (failures.Count > 1)
        {
            throw new AggregateException(failures);
        }
    }

    private static Task StopAsync(FunctionalHost? host, LocalOidcServer? provider, FunctionalDatabase database) =>
        RunEveryStepAsync(
            async () =>
            {
                if (host is not null)
                {
                    await host.DisposeAsync();
                }
            },
            async () =>
            {
                if (provider is not null)
                {
                    await provider.DisposeAsync();
                }
            },
            () => FunctionalDatabase.DropAsync(database.ConnectionString));
}
