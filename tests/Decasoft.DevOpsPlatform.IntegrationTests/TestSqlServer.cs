using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// The nightly pipeline's agent has no SQL Server, so there the run starts one in a container (DEVOPSAPP_SQL_CONTAINER=1);
// locally the tests keep DEVOPSAPP_TEST_SQL or .\LOCALHOST.
[TestClass]
public sealed class TestSqlServer
{
    public const string EnabledVariable = "DEVOPSAPP_SQL_TESTS";
    public const string ContainerVariable = "DEVOPSAPP_SQL_CONTAINER";

    private const string Image = "mcr.microsoft.com/mssql/server:2022-CU27-GDR2-ubuntu-22.04";
    private const string LocalServer = @"Server=.\LOCALHOST;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=True";

    private static MsSqlContainer? s_container;

    /// <summary>A server connection string with no database; each test class appends its own <c>Database=</c>.</summary>
    public static string ConnectionString { get; private set; } = Environment.GetEnvironmentVariable("DEVOPSAPP_TEST_SQL") ?? LocalServer;

    [AssemblyInitialize]
    public static async Task StartContainerAsync(TestContext context)
    {
        if (Environment.GetEnvironmentVariable(EnabledVariable) != "1" || Environment.GetEnvironmentVariable(ContainerVariable) != "1")
        {
            return;
        }

        var container = new MsSqlBuilder(Image).WithPassword(NewPassword()).Build();
        await container.StartAsync(context.CancellationToken);
        s_container = container;

        var builder = new SqlConnectionStringBuilder(container.GetConnectionString());
        builder.Remove("Initial Catalog");
        ConnectionString = builder.ConnectionString;
    }

    [AssemblyCleanup]
    public static async Task StopContainerAsync()
    {
        if (s_container is not null)
        {
            await s_container.DisposeAsync();
        }
    }

    // New per run and in no pipeline variable, log or file of ours; Docker keeps it in the container's settings until
    // the container is removed. The fixed tail meets SQL Server's three-character-class rule whatever the random part is.
    private static string NewPassword() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24)) + "a!";
}
