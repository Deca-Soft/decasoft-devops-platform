using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

/// <summary>
/// The server the SQL tests run on. The nightly pipeline's agent has no SQL Server, so there a run starts one in a container
/// (DEVOPSAPP_SQL_CONTAINER=1); locally the tests keep DEVOPSAPP_TEST_SQL or .\LOCALHOST. Linked into the functional tests,
/// which start the container under their own opt-in variable.
/// </summary>
internal static class SqlServerForTests
{
    public const string ContainerVariable = "DEVOPSAPP_SQL_CONTAINER";

    private const string Image = "mcr.microsoft.com/mssql/server:2022-CU27-GDR2-ubuntu-22.04";
    private const string LocalServer = @"Server=.\LOCALHOST;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=True";

    /// <summary>A server connection string with no database.</summary>
    public static string Configured => Environment.GetEnvironmentVariable("DEVOPSAPP_TEST_SQL") ?? LocalServer;

    public static bool ContainerAskedFor => Environment.GetEnvironmentVariable(ContainerVariable) == "1";

    /// <returns>The started container and its server connection string with no database.</returns>
    public static async Task<(MsSqlContainer Container, string ConnectionString)> StartContainerAsync(CancellationToken cancellationToken)
    {
        var container = new MsSqlBuilder(Image).WithPassword(NewPassword()).Build();
        await container.StartAsync(cancellationToken);
        var builder = new SqlConnectionStringBuilder(container.GetConnectionString());
        builder.Remove("Initial Catalog");
        return (container, builder.ConnectionString);
    }

    // New per run and in no pipeline variable, log or file of ours; Docker keeps it in the container's settings until
    // the container is removed. The fixed tail meets SQL Server's three-character-class rule whatever the random part is.
    private static string NewPassword() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24)) + "a!";
}
