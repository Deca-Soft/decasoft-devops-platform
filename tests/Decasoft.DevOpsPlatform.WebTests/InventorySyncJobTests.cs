using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.UnitTests.Inventory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.WebTests;

// The job as the host registers it, with the database and Azure replaced by fakes.
[TestClass]
public sealed class InventorySyncJobTests
{
    private const string Subscription = "00000000-0000-0000-0000-0000000000a1";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task OneRunOfTheJobRemovesAGroupNoLongerConfigured()
    {
        var ct = TestContext.CancellationToken;
        var time = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-05T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var store = new FakeInventoryStore();
        var azure = new FakeGroupsInventoryReader(new Dictionary<string, int> { ["rg-a"] = 2, ["rg-b"] = 2 });
        var earlier = new InventorySyncCoordinator(
            new FakeOperationRunner(new InventorySync(store, store, store, store, store, store, time), new InventoryScanner(azure)),
            time,
            NullLogger<InventorySyncCoordinator>.Instance);
        await earlier.SyncAsync([Scope("rg-a"), Scope("rg-b")], ct);
        var finished = new JobFinishedSignal();
        await using var factory = new WebHostFactory(
            timeProvider: time,
            settings: new Dictionary<string, string>
            {
                ["Inventory:ResourceGroups:0:SubscriptionId"] = Subscription,
                ["Inventory:ResourceGroups:0:ResourceGroup"] = "rg-a",
                ["Inventory:ScanOnStart"] = "true",
            },
            configureServices: services =>
            {
                services.RemoveAll<IProjectEnvironmentRepository>();
                services.AddSingleton<IProjectEnvironmentRepository>(store);
                services.RemoveAll<IInventoryItemRepository>();
                services.RemoveAll<IInventoryScanRepository>();
                services.RemoveAll<IInventoryRunRepository>();
                services.RemoveAll<IUnitOfWork>();
                services.RemoveAll<IInventoryReader>();
                services.AddSingleton<IInventoryItemRepository>(store);
                services.AddSingleton<IInventoryScanRepository>(store);
                services.AddSingleton<IInventoryRunRepository>(store);
                services.RemoveAll<IInventoryRemovalRefusalRepository>();
                services.RemoveAll<IAuditEntryRepository>();
                services.AddSingleton<IInventoryRemovalRefusalRepository>(store);
                services.AddSingleton<IAuditEntryRepository>(store);
                services.AddSingleton<IUnitOfWork>(store);
                services.AddSingleton<IInventoryReader>(azure);
                services.RemoveAll<JobLeases>();
                services.AddSingleton(TestLeases.For(time));
                services.AddSingleton<ILoggerProvider>(finished);
            });
        var job = (IHostedService)factory.Services.GetRequiredService<IInventorySyncTrigger>();

        await job.StartAsync(ct);
        try
        {
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
        }
        finally
        {
            await job.StopAsync(ct);
        }

        Assert.AreEqual("rg-a-0,rg-a-1", string.Join(',', store.Items.Select(i => i.Name).Order(StringComparer.Ordinal)), "rg-b's rows are deleted.");
        Assert.AreEqual(InventoryScanKind.Removal, store.Scans.Where(s => s.ResourceGroup == "rg-b").MaxBy(s => s.Id)!.Kind);
    }

    private static ResourceGroupScope Scope(string resourceGroup) => ResourceGroupScope.Create(Guid.Parse(Subscription), resourceGroup);

    // Completes when the job logs the end of a run, so the test reads the store only after the job's thread is done with it.
    private sealed class JobFinishedSignal : ILoggerProvider, ILogger
    {
        private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Task => _finished.Task;

        public ILogger CreateLogger(string categoryName) =>
            categoryName.EndsWith(".InventorySyncJob", StringComparison.Ordinal) ? this : NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            var message = formatter(state, exception);
            if (message.StartsWith("Inventory sync finished", StringComparison.Ordinal))
            {
                _finished.TrySetResult();
            }
        }

        public void Dispose()
        {
        }
    }
}
