using Testcontainers.MsSql;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

[TestClass]
public sealed class TestSqlServer
{
    public const string EnabledVariable = "DEVOPSAPP_SQL_TESTS";
    public const string ContainerVariable = SqlServerForTests.ContainerVariable;

    private static MsSqlContainer? s_container;

    /// <summary>A server connection string with no database; each test class appends its own <c>Database=</c>.</summary>
    public static string ConnectionString { get; private set; } = SqlServerForTests.Configured;

    [AssemblyInitialize]
    public static async Task StartContainerAsync(TestContext context)
    {
        if (Environment.GetEnvironmentVariable(EnabledVariable) != "1" || !SqlServerForTests.ContainerAskedFor)
        {
            return;
        }

        (s_container, ConnectionString) = await SqlServerForTests.StartContainerAsync(context.CancellationToken);
    }

    [AssemblyCleanup]
    public static async Task StopContainerAsync()
    {
        if (s_container is not null)
        {
            await s_container.DisposeAsync();
        }
    }
}
