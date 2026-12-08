using Decasoft.DevOpsPlatform.Application.Azure.Changes;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.WebTests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Decasoft.DevOpsPlatform.FunctionalTests;

// The class fixture refuses a host that is wrong at start, names what is wrong, and leaves no database behind.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(Functional.EnabledVariable)]
public sealed class StartupRefusalTests
{
    // Port 1 on loopback refuses at once: a host that used it could reach no database.
    private const string OtherDatabase = "NotAFunctionalTestDatabase";
    private const string Other = $"Server=tcp:127.0.0.1,1;Database={OtherDatabase};Integrated Security=true;Connect Timeout=1";

    public TestContext TestContext { get; set; } = null!;

    [TestInitialize]
    public void RequireEnabled() => Functional.RequireEnabled();

    [TestMethod]
    public async Task AHostOnAnInMemoryRepositoryFailsAtStartAndNamesIt()
    {
        var refusal = await StartRefusedAsync(host => host.ConfigureTestServices(services =>
        {
            services.RemoveAll<IUserRepository>();
            services.AddSingleton<IUserRepository>(new InMemoryUserRepository());
        }));

        Assert.Contains($"{nameof(IUserRepository)} resolves to {typeof(InMemoryUserRepository).FullName}, not a Persistence implementation.", refusal.Message);
    }

    [TestMethod]
    public async Task AHostWhoseResolvedDatabaseIsNotTheClasssOwnFailsAtStartAndNamesTheSetting()
    {
        var refusal = await StartRefusedAsync(host => host.UseSetting("ConnectionStrings:platformdb", Other));

        Assert.Contains($"ConnectionStrings:platformdb names the database '{OtherDatabase}'", refusal.Message);
    }

    [TestMethod]
    public async Task AConnectionStringInTheMachinesEnvironmentLeavesTheHostOnTheClasssOwnDatabase()
    {
        const string Variable = "ConnectionStrings__platformdb";
        var machine = Environment.GetEnvironmentVariable(Variable);
        Environment.SetEnvironmentVariable(Variable, Other);
        try
        {
            await using var fixture = await ClassFixture.StartAsync(TestContext.CancellationToken);

            Assert.AreEqual(string.Empty, StartupChecks.DatabaseProblems(fixture.Host.Services, fixture.Database.Name));
        }
        finally
        {
            Environment.SetEnvironmentVariable(Variable, machine);
        }
    }

    [TestMethod]
    public async Task ACallToAnAzurePortWhileTheHostStartsFailsTheStart()
    {
        var refusal = await StartRefusedAsync(host => host.ConfigureTestServices(services => services.AddHostedService<CallsTheChangeFeedAtStart>()));

        Assert.Contains("Azure port called: IChangeFeed", refusal.Message);
    }

    private async Task<InvalidOperationException> StartRefusedAsync(Action<IWebHostBuilder> configureHost)
    {
        var before = await FunctionalDatabaseCountAsync();
        ClassFixture? started = null;
        try
        {
            var refusal = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => started = await ClassFixture.StartAsync(TestContext.CancellationToken, configureHost));

            Assert.AreEqual(before, await FunctionalDatabaseCountAsync(), "The refused start left its database behind.");
            return refusal;
        }
        finally
        {
            if (started is not null)
            {
                await started.DisposeAsync();
            }
        }
    }

    private static async Task<int> FunctionalDatabaseCountAsync()
    {
        await using var connection = new SqlConnection(FunctionalRun.Server);
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT COUNT(*) FROM sys.databases WHERE name LIKE 'DevopsAppFunctional[_]%'", connection);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>As a job that reads the change feed at start and only logs a failure: nothing but the leak check sees the call.</summary>
    private sealed class CallsTheChangeFeedAtStart(IChangeFeed feed) : IHostedService
    {
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            try
            {
                await feed.ReceiveAsync(1, cancellationToken);
            }
            catch (InvalidOperationException)
            {
            }
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
