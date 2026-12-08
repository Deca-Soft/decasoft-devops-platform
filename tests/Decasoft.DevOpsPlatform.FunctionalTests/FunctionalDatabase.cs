using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.FunctionalTests;

/// <summary>One test class's own database: made and migrated before its host starts, dropped after its last test.</summary>
internal sealed class FunctionalDatabase
{
    public const string NamePrefix = "DevopsAppFunctional_";

    private FunctionalDatabase(string connectionString, string name)
    {
        ConnectionString = connectionString;
        Name = name;
    }

    public string Name { get; }

    public string ConnectionString { get; }

    /// <param name="server">A server connection string with no database.</param>
    public static async Task<FunctionalDatabase> CreateAsync(string server, CancellationToken cancellationToken)
    {
        var name = NamePrefix + Guid.NewGuid().ToString("N");
        var database = new FunctionalDatabase(new SqlConnectionStringBuilder(server) { InitialCatalog = name }.ConnectionString, name);
        // A test database only: the host never migrates, and production migrations run from a script or bundle (docs/18).
        try
        {
            await using var services = Persistence(database.ConnectionString);
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.MigrateAsync(cancellationToken);
            return database;
        }
        catch (Exception failure)
        {
            // MigrateAsync makes the database before the first migration, so a failure or a cancellation after it leaves one behind.
            try
            {
                await DropAsync(database.ConnectionString);
            }
            catch (SqlException dropFailure)
            {
                throw new AggregateException(failure, dropFailure);
            }

            throw;
        }
    }

    /// <summary>Drops this suite's databases made over an hour ago: a run that was stopped never reached its class cleanup.</summary>
    /// <param name="server">A server connection string with no database.</param>
    public static async Task DropStaleAsync(string server, CancellationToken cancellationToken)
    {
        var names = new List<string>();
        await using (var connection = new SqlConnection(server))
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = Command(
                connection,
                "SELECT name FROM sys.databases WHERE name LIKE @pattern AND create_date < DATEADD(HOUR, -1, GETDATE())",
                [("@pattern", NamePrefix.Replace("_", "[_]", StringComparison.Ordinal) + "%")]);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                names.Add(reader.GetString(0));
            }
        }

        foreach (var name in names.Where(name => name.StartsWith(NamePrefix, StringComparison.Ordinal)))
        {
            await DropAsync(new SqlConnectionStringBuilder(server) { InitialCatalog = name }.ConnectionString);
        }
    }

    /// <exception cref="InvalidOperationException">The connection string names no database, or one this suite did not make.</exception>
    public static async Task DropAsync(string connectionString)
    {
        var name = new SqlConnectionStringBuilder(connectionString).InitialCatalog;
        if (!name.StartsWith(NamePrefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Refused to delete the database '{name}': the functional tests delete only databases named {NamePrefix}<guid>.");
        }

        await using var services = Persistence(connectionString);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.EnsureDeletedAsync();
    }

    public async Task<T> ScalarAsync<T>(string sql, params IReadOnlyList<(string Name, object Value)> parameters)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = Command(connection, sql, parameters);
        var value = await command.ExecuteScalarAsync();
        return (T)(value is DBNull ? null : value)!;
    }

    public async Task<IReadOnlyList<object[]>> RowsAsync(string sql, params IReadOnlyList<(string Name, object Value)> parameters)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = Command(connection, sql, parameters);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<object[]>();
        while (await reader.ReadAsync())
        {
            var row = new object[reader.FieldCount];
            reader.GetValues(row);
            rows.Add(row);
        }

        return rows;
    }

    /// <summary>The number of rows in every table, history tables included, by table name.</summary>
    public async Task<IReadOnlyDictionary<string, long>> RowCountsAsync()
    {
        var tables = await RowsAsync("SELECT QUOTENAME(SCHEMA_NAME(schema_id)) + '.' + QUOTENAME(name) FROM sys.tables ORDER BY 1");
        var counts = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in tables.Select(row => (string)row[0]))
        {
            // The names come from sys.tables, quoted by QUOTENAME.
#pragma warning disable CA2100
            counts[table] = await ScalarAsync<long>($"SELECT COUNT_BIG(*) FROM {table}");
#pragma warning restore CA2100
        }

        return counts;
    }

    /// <returns>Null when the person has never signed in with an app role, so has no platform user.</returns>
    public async Task<int?> UserIdAsync(Guid objectId) =>
        await ScalarAsync<object?>("SELECT Id FROM dbo.Users WHERE ObjectId = @objectId", ("@objectId", objectId)) as int?;

    private static SqlCommand Command(SqlConnection connection, string sql, IReadOnlyList<(string Name, object Value)> parameters)
    {
#pragma warning disable CA2100 // The tests' own statements, with every value passed as a parameter.
        var command = new SqlCommand(sql, connection);
#pragma warning restore CA2100
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }

    private static ServiceProvider Persistence(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddPersistence(connectionString);
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<ICurrentUser, NoUser>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private sealed class NoUser : ICurrentUser
    {
        public int UserId => throw new InvalidOperationException("Migrating or dropping the database needs no signed-in user.");

        public Guid ObjectId => throw new InvalidOperationException("Migrating or dropping the database needs no signed-in user.");

        public IReadOnlyList<string> Roles => throw new InvalidOperationException("Migrating or dropping the database needs no signed-in user.");
    }
}
