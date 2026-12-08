using Microsoft.Playwright;
using Testcontainers.MsSql;

namespace Decasoft.DevOpsPlatform.FunctionalTests;

[TestClass]
public sealed class FunctionalRun
{
    /// <summary>
    /// Every Playwright action and assertion here, locally and in the nightly: a page waits on SQL and on the preview job, in the
    /// nightly on a SQL Server container sharing a hosted agent's two cores, where the 5-second default fails a slow but working page.
    /// </summary>
    public const float TimeoutMilliseconds = 15_000;

    private static MsSqlContainer? s_container;

    /// <summary>A server connection string with no database; each test class makes its own database there.</summary>
    internal static string Server { get; private set; } = SqlServerForTests.Configured;

    [AssemblyInitialize]
    public static async Task StartAsync(TestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Assertions.SetDefaultExpectTimeout(TimeoutMilliseconds);
        if (!Functional.IsEnabled)
        {
            return;
        }

        if (SqlServerForTests.ContainerAskedFor)
        {
            (s_container, Server) = await SqlServerForTests.StartContainerAsync(context.CancellationToken);
        }

        await FunctionalDatabase.DropStaleAsync(Server, context.CancellationToken);
    }

    [AssemblyCleanup]
    public static async Task StopAsync()
    {
        await Browser.CloseAsync();
        if (s_container is not null)
        {
            await s_container.DisposeAsync();
        }
    }
}
