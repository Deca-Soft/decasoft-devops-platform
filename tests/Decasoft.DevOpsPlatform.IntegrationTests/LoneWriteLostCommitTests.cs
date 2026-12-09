using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Jobs;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// The writes outside ExecuteInTransactionAsync: the execution strategy runs the lone statement again on its own.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(TestSqlServer.EnabledVariable)]
public sealed class LoneWriteLostCommitTests
{
    private const string Job = "inventory-sync";
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(5);

    private readonly LostCommitAnswer _commits = new();
    private readonly FakeTimeProvider _time = new(Now);
    private ServiceProvider? _services;

    public TestContext TestContext { get; set; } = null!;

    [TestInitialize]
    public async Task CreateDatabaseAsync()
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
        services.ConfigureDbContext<PlatformDbContext>(options => options.AddInterceptors(_commits));
        services.AddSingleton<TimeProvider>(_time);
        services.AddScoped<ICurrentUser, NoUser>();
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        // A test database only: production migrations run from a script or bundle, never from code (docs/18).
        await using var scope = _services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.MigrateAsync(TestContext.CancellationToken);
    }

    [TestCleanup]
    public async Task DropDatabaseAsync()
    {
        if (_services is null)
        {
            return;
        }

        await using (var scope = _services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.EnsureDeletedAsync();
        }

        await _services.DisposeAsync();
    }

    [TestMethod]
    public async Task AFirstSignInWhoseCommitAnswerWasLostStoresOneUserAndReturnsIt()
    {
        var objectId = Guid.NewGuid();

        _commits.LoseNextAnswer();
        var userId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(objectId, [], TestContext.CancellationToken));

        var stored = await InScopeAsync<PlatformDbContext, List<int>>(db => db.Set<User>().Where(u => u.ObjectId == objectId).Select(u => u.Id).ToListAsync(TestContext.CancellationToken));
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"{userId}", string.Join(',', stored));
    }

    [TestMethod]
    public async Task ARolesUpdateAtSignInWhoseCommitAnswerWasLostIsStoredOnceAndReturnsTheUser()
    {
        var objectId = Guid.NewGuid();
        var userId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(objectId, [AppRoles.Requester], TestContext.CancellationToken));

        _commits.LoseNextAnswer();
        var again = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(objectId, [AppRoles.Approver], TestContext.CancellationToken));

        var stored = await InScopeAsync<PlatformDbContext, List<string>>(async db => (await db.Set<User>().Where(u => u.ObjectId == objectId).ToListAsync(TestContext.CancellationToken))
            .ConvertAll(u => $"{u.Id}|{u.RolesAtLastSignIn}|{u.Version}"));
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual(userId, again);
        Assert.AreEqual($"{userId}|{UserRoles.Approver}|1", string.Join(';', stored), "Stored once: one Version step from the first sign-in's 0.");
    }

    [TestMethod]
    public async Task ALeaseInsertWhoseCommitAnswerWasLostIsHeldByItsOwner()
    {
        var owner = Guid.NewGuid();

        _commits.LoseNextAnswer(CommandSource.SaveChanges);
        var attempt = await AcquireAsync(owner);

        Assert.AreEqual(1, _commits.Lost);
        Assert.IsTrue(attempt.Acquired);
        Assert.AreEqual($"{owner}|{Now + LeaseDuration}", await LeasesAsync());
    }

    [TestMethod]
    public async Task ALeaseTakeWhoseAnswerWasLostIsRunAgainAndStillTakenByItsOwner()
    {
        Assert.IsTrue((await AcquireAsync(Guid.NewGuid())).Acquired);
        _time.Advance(LeaseDuration + TimeSpan.FromMinutes(1));
        var owner = Guid.NewGuid();

        _commits.LoseNextAnswer(CommandSource.ExecuteUpdate);
        var attempt = await AcquireAsync(owner);

        Assert.AreEqual(1, _commits.Lost);
        Assert.IsTrue(attempt.Acquired, "The UPDATE run again matches its own owner, now that the lease is no longer expired.");
        Assert.AreEqual($"{owner}|{_time.GetUtcNow() + LeaseDuration}", await LeasesAsync());
    }

    [TestMethod]
    public async Task ARetentionDeleteWhoseAnswerWasLostIsRunAgainAndReportsOnlyWhatTheRetryDeleted()
    {
        var ct = TestContext.CancellationToken;
        var runIds = new List<int>();
        for (var i = 0; i < 3; i++)
        {
            var run = await InScopeAsync<InventoryRuns, InventoryRunStarted>(runs => runs.StartAsync(Guid.NewGuid(), ct));
            await InScopeAsync<InventoryRuns>(runs => runs.FinishAsync(run.InventoryRunId, run.Version, ct));
            runIds.Add(run.InventoryRunId);
        }

        _time.Advance(TimeSpan.FromDays(2));

        _commits.LoseNextAnswer(CommandSource.ExecuteDelete);
        var result = await InScopeAsync<InventoryRetention, InventoryRetentionResult>(r => r.DeleteExpiredAsync(TimeSpan.FromDays(1), ct));

        var left = await InScopeAsync<PlatformDbContext, List<int>>(db => db.Set<InventoryRun>().Select(r => r.Id).ToListAsync(ct));
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"{runIds[^1]}", string.Join(',', left), "The newest finished run is kept; the older two are deleted.");
        Assert.AreEqual(0, result.RunsDeleted, "The first attempt deleted them; the retried statement found nothing more.");
    }

    private Task<JobLeaseAttempt> AcquireAsync(Guid owner) =>
        InScopeAsync<JobLeases, JobLeaseAttempt>(l => l.TryAcquireAsync(Job, owner, LeaseDuration, TestContext.CancellationToken));

    private Task<string> LeasesAsync() =>
        InScopeAsync<PlatformDbContext, string>(async db => string.Join(';', await db.Set<JobLease>()
            .Where(l => l.Name == Job).Select(l => $"{l.OwnerId}|{l.ExpiresAtUtc}").ToListAsync(TestContext.CancellationToken)));

    private async Task<TResult> InScopeAsync<TService, TResult>(Func<TService, Task<TResult>> operation)
        where TService : notnull
    {
        await using var scope = _services!.CreateAsyncScope();
        return await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private async Task InScopeAsync<TService>(Func<TService, Task> operation)
        where TService : notnull
    {
        await using var scope = _services!.CreateAsyncScope();
        await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    // The first sign-in and the jobs run before there is a signed-in user.
    private sealed class NoUser : ICurrentUser
    {
        public int UserId => throw Refused();

        public Guid ObjectId => throw Refused();

        public IReadOnlyList<string> Roles => throw Refused();

        private static InvalidOperationException Refused() => new("These writes must not need a signed-in user.");
    }
}
