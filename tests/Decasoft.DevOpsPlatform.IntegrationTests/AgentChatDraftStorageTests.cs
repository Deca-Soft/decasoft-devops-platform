using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// The AgentChatDrafts migration (DOP-162): the draft columns on Conversations and the Assistant origin and provenance.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(TestSqlServer.EnabledVariable)]
public sealed class AgentChatDraftStorageTests
{
    private const string PreviousMigration = "20261209011629_RequestsByLastChange";
    private const string ThisMigration = "AgentChatDrafts";
    private const int CheckConstraintViolation = 547;

    private ServiceProvider? _services;

    public TestContext TestContext { get; set; } = null!;

    [TestInitialize]
    public void CreateServices()
    {
        if (Environment.GetEnvironmentVariable(TestSqlServer.EnabledVariable) != "1")
        {
            Assert.Inconclusive("SQL integration tests are off. Set DEVOPSAPP_SQL_TESTS=1 to run them locally.");
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddTestStepUpEvidence();
        services.AddPersistence($"{TestSqlServer.ConnectionString};Database=DevopsAppTest_{Guid.NewGuid():N}");
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<ICurrentUser>(_ => new TestCurrentUser());
        services.AddSingleton<IEntraDirectory>(new WebTests.EntitledEntraDirectory());
        services.AddSingleton(new EntraCheckSettings(Application: null));
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    [TestCleanup]
    public async Task DropDatabaseAsync()
    {
        if (_services is null)
        {
            return;
        }

        await InScopeAsync<PlatformDbContext>(db => db.Database.EnsureDeletedAsync(TestContext.CancellationToken));
        await _services.DisposeAsync();
    }

    // A generated script compiles each migration as one batch, and sqlcmd runs it with QUOTED_IDENTIFIER off (DOP-150).
    [TestMethod]
    public async Task TheMigrationAppliesAsASqlScriptToADatabaseWithAConversationAndKeepsItWithoutADraft()
    {
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(PreviousMigration, TestContext.CancellationToken));
        var owner = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [], TestContext.CancellationToken));
        await SqlAsync($"INSERT INTO [Conversations] ([PublicId], [CreationKey], [OwnerUserId], [Status], [CountedRefusals], [CreatedAtUtc], [LastActivityUtc], [Version]) VALUES (NEWID(), NEWID(), {owner}, N'Open', 0, SYSUTCDATETIME(), SYSUTCDATETIME(), 0);");
        var script = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(db.GetService<IMigrator>().GenerateScript(PreviousMigration, ThisMigration)));

        await InScopeAsync<PlatformDbContext>(db => MigrationScript.RunAsSqlcmdAsync(db.Database.GetConnectionString()!, script, TestContext.CancellationToken));

        Assert.AreEqual("0|True", await InScopeAsync<PlatformDbContext, string>(async db =>
        {
            var row = await db.Database.SqlQueryRaw<DraftColumns>("SELECT [DraftVersion], [DraftJson] FROM [Conversations]").SingleAsync(TestContext.CancellationToken);
            return $"{row.DraftVersion}|{row.DraftJson is null}";
        }));
        var refused = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync("UPDATE [Conversations] SET [DraftVersion] = 1;"));
        Assert.AreEqual(CheckConstraintViolation, refused.Number, "A draft version needs its draft.");
    }

    private Task SqlAsync(string sql) => InScopeAsync<PlatformDbContext>(db => db.Database.ExecuteSqlRawAsync(sql, TestContext.CancellationToken));

    private async Task<TResult> InScopeAsync<TService, TResult>(Func<TService, Task<TResult>> operation)
        where TService : notnull
    {
        using var scope = _services!.CreateScope();
        return await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private async Task InScopeAsync<TService>(Func<TService, Task> operation)
        where TService : notnull
    {
        using var scope = _services!.CreateScope();
        await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private sealed record DraftColumns(int DraftVersion, string? DraftJson);
}
