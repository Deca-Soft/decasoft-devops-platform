using Testcontainers.MsSql;

namespace Decasoft.DevOpsPlatform.FunctionalTests;

[TestClass]
public sealed class FunctionalRun
{
    private static MsSqlContainer? s_container;

    /// <summary>A server connection string with no database; each test class makes its own database there.</summary>
    internal static string Server { get; private set; } = SqlServerForTests.Configured;

    [AssemblyInitialize]
    public static async Task StartContainerAsync(TestContext context)
    {
        if (!Functional.IsEnabled || !SqlServerForTests.ContainerAskedFor)
        {
            return;
        }

        (s_container, Server) = await SqlServerForTests.StartContainerAsync(context.CancellationToken);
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
