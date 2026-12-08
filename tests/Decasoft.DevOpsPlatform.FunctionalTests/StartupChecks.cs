using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Decasoft.DevOpsPlatform.FunctionalTests;

/// <summary>
/// What the host must be before any of its jobs runs: on the class's own database, and on the Persistence repositories,
/// unit of work and job leases, so no in-memory stand-in hides a query from SQL.
/// </summary>
internal static class StartupChecks
{
    public static IReadOnlyList<Type> PersistedPorts { get; } =
        [.. typeof(IUnitOfWork).Assembly.GetExportedTypes()
            .Where(type => type.IsInterface && type.Name.StartsWith('I') && type.Name.EndsWith("Repository", StringComparison.Ordinal))
            .Append(typeof(IUnitOfWork))
            .OrderBy(type => type.Name, StringComparer.Ordinal)];

    public static string DatabaseProblems(IServiceProvider services, string expectedDatabase)
    {
        var problems = new List<string>();
        var configured = services.GetRequiredService<IConfiguration>().GetConnectionString("platformdb");
        var configuredDatabase = configured is null ? null : new SqlConnectionStringBuilder(configured).InitialCatalog;
        if (configuredDatabase != expectedDatabase)
        {
            problems.Add($"ConnectionStrings:platformdb names the database '{configuredDatabase}', not this class's {expectedDatabase}: an environment variable or setting on this machine overrides the test's.");
        }

        using var scope = services.CreateScope();
        var used = scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.GetConnectionString();
        var usedDatabase = used is null ? null : new SqlConnectionStringBuilder(used).InitialCatalog;
        if (usedDatabase != expectedDatabase)
        {
            problems.Add($"The host's database context uses the database '{usedDatabase}', not this class's {expectedDatabase}.");
        }

        return string.Join(Environment.NewLine, problems);
    }

    public static string PersistenceProblems(IServiceProvider services, IServiceCollection registrations)
    {
        var persistence = typeof(DependencyInjection).Assembly;
        var problems = new List<string>();
        using var scope = services.CreateScope();
        foreach (var port in PersistedPorts)
        {
            var resolved = scope.ServiceProvider.GetService(port);
            if (resolved?.GetType().Assembly != persistence)
            {
                problems.Add($"{port.Name} resolves to {resolved?.GetType().FullName ?? "nothing"}, not a Persistence implementation.");
            }
        }

        // JobLeases is an Application class: real only when the container builds it over the repository and unit of work above.
        var leases = registrations.LastOrDefault(descriptor => descriptor.ServiceType == typeof(JobLeases));
        if (leases is not { ImplementationType: { } type } || type != typeof(JobLeases))
        {
            problems.Add($"{nameof(JobLeases)} is not built by the container over the Persistence lease repository.");
        }

        return string.Join(Environment.NewLine, problems);
    }

    /// <summary>Runs before every other hosted service: a host on another database or on an in-memory stand-in never starts a job.</summary>
    public sealed class Guard(IServiceProvider services, IServiceCollection registrations, string expectedDatabase) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            var problems = string.Join(
                Environment.NewLine,
                new[] { DatabaseProblems(services, expectedDatabase), PersistenceProblems(services, registrations) }.Where(text => text.Length > 0));
            return problems.Length == 0
                ? Task.CompletedTask
                : throw new InvalidOperationException("The functional test host refused to start:" + Environment.NewLine + problems);
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
