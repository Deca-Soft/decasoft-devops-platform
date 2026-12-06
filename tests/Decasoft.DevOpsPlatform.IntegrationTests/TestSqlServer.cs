using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

/// <summary>
/// The SQL Server the integration tests create their throwaway databases on: a SQL Server 2022 container for this run
/// when <see cref="ContainerVariable"/> is 1 (the nightly pipeline), otherwise DEVOPSAPP_TEST_SQL or <c>.\LOCALHOST</c>.
/// </summary>
[TestClass]
public sealed class TestSqlServer
{
    public const string EnabledVariable = "DEVOPSAPP_SQL_TESTS";
    public const string ContainerVariable = "DEVOPSAPP_SQL_CONTAINER";

    private const string Image = "mcr.microsoft.com/mssql/server:2022-latest";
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

    // Made here and kept in memory only, so no pipeline variable, log or file ever holds it. The fixed tail meets
    // SQL Server's rule of three character classes whatever the random part turns out to be.
    private static string NewPassword() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24)) + "a!";
}
