using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// Two service providers on one database play two Web instances (scale-out, a slot, or a deploy's overlap).
[TestClass]
[TestCategory("LocalOnly")]
[CICondition(ConditionMode.Exclude)]
public sealed class InventoryJobLeaseTests
{
    private static readonly Guid Subscription = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly ResourceGroupScope GroupA = ResourceGroupScope.Create(Subscription, "rg-a");
    private static readonly ResourceGroupScope GroupB = ResourceGroupScope.Create(Subscription, "rg-b");
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Retention = TimeSpan.FromDays(30);
    private static readonly JobLeaseTiming Timing = new(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1));
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly List<ServiceProvider> _instances = [];
    private string? _connectionString;

    public TestContext TestContext { get; set; } = null!;

    [TestInitialize]
    public async Task CreateDatabaseAsync()
    {
        if (Environment.GetEnvironmentVariable("DEVOPSAPP_SQL_TESTS") != "1")
        {
            Assert.Inconclusive("SQL integration tests are off. Set DEVOPSAPP_SQL_TESTS=1 to run them locally.");
        }

        var server = Environment.GetEnvironmentVariable("DEVOPSAPP_TEST_SQL")
            ?? @"Server=.\LOCALHOST;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=True";
        _connectionString = $"{server};Database=DevopsAppTest_{Guid.NewGuid():N}";

        // A test database only: production migrations run from a script or bundle, never from code (docs/18).
        await using var scope = Instance(new GatedReader(), new FakeTimeProvider(Now)).CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.MigrateAsync(TestContext.CancellationToken);
    }

    [TestCleanup]
    public async Task DropDatabaseAsync()
    {
        if (_instances.Count == 0)
        {
            return;
        }

        await using (var scope = _instances[0].CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.EnsureDeletedAsync();
        }

        foreach (var instance in _instances)
        {
            await instance.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task TwoInstancesStartedAtOnceProduceOneRun()
    {
        var ct = TestContext.CancellationToken;
        var time = new FakeTimeProvider(Now);
        var readerA = new GatedReader();
        var readerB = new GatedReader();
        var a = Instance(readerA, time).GetRequiredService<InventorySyncCoordinator>();
        var b = Instance(readerB, time).GetRequiredService<InventorySyncCoordinator>();

        var runA = Task.Run(() => a.RunAsync([GroupA], Retention, Timing, ct), ct);
        var runB = Task.Run(() => b.RunAsync([GroupA], Retention, Timing, ct), ct);
        // Each reader holds its run inside the scan until both runs got as far as they will: either into the scan or done.
        var first = await Task.WhenAny(readerA.Entered, readerB.Entered).WaitAsync(Patience, ct);
        var (otherRun, otherEntered) = first == readerA.Entered ? (runB, readerB.Entered) : (runA, readerA.Entered);
        await Task.WhenAny(otherRun, otherEntered).WaitAsync(Patience, ct);
        readerA.Open();
        readerB.Open();
        var ends = await Task.WhenAll(runA, runB).WaitAsync(Patience, ct);

        Assert.AreEqual(1, await CountAsync<InventoryRun>(), "Only the instance holding the lease starts a run.");
        Assert.AreEqual(1, readerA.Reads + readerB.Reads, "Only one instance read Azure.");
        Assert.AreEqual(1, await CountAsync<InventoryScan>());
        CollectionAssert.AreEquivalent(new[] { InventoryRunEnd.Ran, InventoryRunEnd.LeaseHeldElsewhere }, ends.Select(e => e.End).ToArray());
    }

    [TestMethod]
    public async Task ALeaseLeftByADeadProcessPassesToAnotherOnlyOnceItExpires()
    {
        var ct = TestContext.CancellationToken;
        var time = new FakeTimeProvider(Now);
        var dead = Instance(new GatedReader(), time);
        await using (var scope = dead.CreateAsyncScope())
        {
            var acquired = await scope.ServiceProvider.GetRequiredService<JobLeases>().TryAcquireAsync(InventorySyncCoordinator.LeaseName, Guid.NewGuid(), Timing.Duration, ct);
            Assert.IsTrue(acquired.Acquired, "Arranged: a process took the lease and died without releasing it.");
        }

        var reader = new GatedReader();
        reader.Open();
        var other = Instance(reader, time).GetRequiredService<InventorySyncCoordinator>();

        time.Advance(Timing.Duration - TimeSpan.FromSeconds(1));
        var early = await other.RunAsync([GroupA], Retention, Timing, ct);

        Assert.AreEqual(InventoryRunEnd.LeaseHeldElsewhere, early.End);
        Assert.AreEqual(0, await CountAsync<InventoryRun>());
        Assert.AreEqual(0, reader.Reads);

        time.Advance(TimeSpan.FromSeconds(1));
        var onExpiry = await other.RunAsync([GroupA], Retention, Timing, ct);

        Assert.AreEqual(InventoryRunEnd.Ran, onExpiry.End);
        Assert.AreEqual(1, await CountFinishedRunsAsync());
        Assert.AreEqual(1, reader.Reads);
    }

    [TestMethod]
    public async Task ARunWhoseLeaseAnotherProcessTookStopsBeforeItsNextWrite()
    {
        var ct = TestContext.CancellationToken;
        var time = new FakeTimeProvider(Now);
        var other = Instance(new GatedReader(), time);
        var reader = new GatedReader
        {
            // The run stalls past its lease inside the read, and another process takes the expired lease.
            OnRead = async () =>
            {
                time.Advance(Timing.Duration + TimeSpan.FromSeconds(1));
                await using var scope = other.CreateAsyncScope();
                var taken = await scope.ServiceProvider.GetRequiredService<JobLeases>().TryAcquireAsync(InventorySyncCoordinator.LeaseName, Guid.NewGuid(), Timing.Duration, ct);
                Assert.IsTrue(taken.Acquired, "Arranged: the expired lease went to the other process.");
            },
        };
        reader.Open();
        var stalled = Instance(reader, time).GetRequiredService<InventorySyncCoordinator>();

        var result = await stalled.RunAsync([GroupA, GroupB], Retention, Timing, ct);

        Assert.AreEqual(InventoryRunEnd.LeaseLost, result.End);
        Assert.AreEqual(0, await CountAsync<InventoryItem>(), "The batch read before the loss is not written.");
        var scan = await SingleScanAsync();
        Assert.AreEqual("rg-a|Running", $"{scan.ResourceGroup}|{scan.Status}", "rg-b never starts, and rg-a's scan is neither completed nor marked failed.");
        Assert.AreEqual(0, await CountFinishedRunsAsync());
    }

    private ServiceProvider Instance(IInventoryReader reader, TimeProvider time)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddSingleton(time);
        services.AddPersistence(_connectionString!);
        services.AddScoped<ICurrentUser, NoUser>();
        services.AddSingleton(reader);
        services.AddSingleton<IBackgroundOperationRunner, ScopePerOperationRunner>();
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        _instances.Add(provider);
        return provider;
    }

    private async Task<int> CountAsync<TEntity>()
        where TEntity : class
    {
        await using var scope = _instances[0].CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Set<TEntity>().CountAsync(TestContext.CancellationToken);
    }

    private async Task<int> CountFinishedRunsAsync()
    {
        await using var scope = _instances[0].CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Set<InventoryRun>().CountAsync(r => r.FinishedAtUtc != null, TestContext.CancellationToken);
    }

    private async Task<(string ResourceGroup, InventoryScanStatus Status)> SingleScanAsync()
    {
        await using var scope = _instances[0].CreateAsyncScope();
        var scan = await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Set<InventoryScan>()
            .Select(s => new { s.ResourceGroup, s.Status })
            .SingleAsync(TestContext.CancellationToken);
        return (scan.ResourceGroup, scan.Status);
    }

    // One site per read; the first read waits at the gate until the test opens it.
    private sealed class GatedReader : IInventoryReader
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _reads;

        public Task Entered => _entered.Task;

        public int Reads => Volatile.Read(ref _reads);

        public Func<Task>? OnRead { get; init; }

        public void Open() => _gate.TrySetResult();

        public async Task<InventoryPage> ReadPageAsync(ResourceGroupScope scope, string? continuationToken, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(scope);
            Interlocked.Increment(ref _reads);
            _entered.TrySetResult();
            await _gate.Task.WaitAsync(cancellationToken);
            if (OnRead is { } onRead)
            {
                await onRead();
            }

            InventoryResource site = new(
                $"/subscriptions/{scope.SubscriptionId}/resourceGroups/{scope.ResourceGroupName}/providers/Microsoft.Web/sites/web",
                "web",
                "Microsoft.Web/sites",
                "westeurope",
                new Dictionary<string, string>());
            return new InventoryPage([site], ContinuationToken: null, TotalRecords: 1);
        }
    }

    // The host's BackgroundOperationRunner is internal to the Web host: the same scope per step, written again here.
    private sealed class ScopePerOperationRunner(IServiceScopeFactory scopes) : IBackgroundOperationRunner
    {
        public async Task<TResult> RunAsync<TService, TResult>(Func<TService, CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
            where TService : notnull
        {
            await using var scope = scopes.CreateAsyncScope();
            return await operation(scope.ServiceProvider.GetRequiredService<TService>(), cancellationToken);
        }

        public async Task RunAsync<TService>(Func<TService, CancellationToken, Task> operation, CancellationToken cancellationToken)
            where TService : notnull
        {
            await using var scope = scopes.CreateAsyncScope();
            await operation(scope.ServiceProvider.GetRequiredService<TService>(), cancellationToken);
        }
    }

    private sealed class NoUser : ICurrentUser
    {
        public int UserId => throw Refused();

        public Guid ObjectId => throw Refused();

        public IReadOnlyList<string> Roles => throw Refused();

        private static InvalidOperationException Refused() => new("The inventory sync must not need a signed-in user.");
    }
}
