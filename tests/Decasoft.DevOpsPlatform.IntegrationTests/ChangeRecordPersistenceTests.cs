using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Azure.Changes;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Changes;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

/// <summary>
/// The change record table on a real SQL Server: the migration applies, the unique index turns a second
/// delivery into <see cref="PersistenceErrorCodes.DuplicateKey"/>, and the unit of work recovers from it.
/// Uses a throwaway database on the developer's server (DEVOPSAPP_TEST_SQL, default <c>.\LOCALHOST</c>).
/// </summary>
[TestClass]
[TestCategory("LocalOnly")]
[CICondition(ConditionMode.Exclude)]
public sealed class ChangeRecordPersistenceTests
{
    private const string QueueAccount = "stqueue";

    private static readonly Guid DeliveryPrincipal = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static ServiceProvider? s_services;

    public TestContext TestContext { get; set; } = null!;

    [ClassInitialize]
    public static async Task CreateDatabaseAsync(TestContext context)
    {
        if (Environment.GetEnvironmentVariable("DEVOPSAPP_SQL_TESTS") != "1")
        {
            return;
        }

        var server = Environment.GetEnvironmentVariable("DEVOPSAPP_TEST_SQL")
            ?? @"Server=.\LOCALHOST;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=True";
        var connectionString = $"{server};Database=DevopsAppTest_{Guid.NewGuid():N}";

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddPersistence(connectionString);
        services.AddScoped<ICurrentUser, TestUser>();
        services.AddSingleton<IChangeFeed>(new ListFeed());
        services.AddSingleton(new ChangeNoiseRule(DeliveryPrincipal, QueueAccount));
        s_services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        // A test database only: production migrations run from a script or bundle, never from code (docs/18).
        await using var scope = s_services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.MigrateAsync(context.CancellationToken);
    }

    [ClassCleanup]
    public static async Task DropDatabaseAsync()
    {
        if (s_services is null)
        {
            return;
        }

        await using (var scope = s_services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.EnsureDeletedAsync();
        }

        await s_services.DisposeAsync();
    }

    [TestMethod]
    public async Task ASecondInsertOfTheSameEventIsADuplicateKeyAndTheContextRecovers()
    {
        var services = RequireDatabase();
        await using var scope = services.CreateAsyncScope();
        var records = scope.ServiceProvider.GetRequiredService<IResourceChangeRecordRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        records.Add(Record("evt-1"));
        await unitOfWork.SaveAsync(TestContext.CancellationToken);
        Assert.IsTrue(await records.ExistsAsync("topic-a", "evt-1", TestContext.CancellationToken));

        records.Add(Record("evt-1"));
        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => unitOfWork.SaveAsync(TestContext.CancellationToken));
        Assert.AreEqual(PersistenceErrorCodes.DuplicateKey, error.Code);
        Assert.AreEqual(DomainErrorKind.Conflict, error.Kind);

        // The rejected row was dropped from the context, so the next save works.
        records.Add(Record("evt-2"));
        await unitOfWork.SaveAsync(TestContext.CancellationToken);
        Assert.IsTrue(await records.ExistsAsync("topic-a", "evt-2", TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task IngestionRecordsAnEventOnceAcrossTwoDeliveries()
    {
        var services = RequireDatabase();
        var feed = (ListFeed)services.GetRequiredService<IChangeFeed>();
        var change = new ResourceChange("topic-b", "evt-redelivered", "Microsoft.Resources.ResourceWriteSuccess",
            "Microsoft.Storage/storageAccounts/write", "/subscriptions/s/resourceGroups/rg/providers/x/y", "Succeeded",
            DateTimeOffset.UtcNow, Guid.NewGuid(), "User", null);

        feed.Enqueue(new ChangeFeedMessage("m1", "r1", 1, change, ReadOnlyMemory<byte>.Empty));
        var first = await IngestInNewScopeAsync(services);
        feed.Enqueue(new ChangeFeedMessage("m2", "r2", 1, change, ReadOnlyMemory<byte>.Empty));
        var second = await IngestInNewScopeAsync(services);

        Assert.AreEqual(1, first.Recorded);
        Assert.AreEqual(0, second.Recorded);
        Assert.AreEqual(1, second.Duplicates);
    }

    [TestMethod]
    public async Task DeliveryNoiseLeavesNoRowWhileTheSameCallsOtherOperationsAndOtherCallersAreStored()
    {
        var services = RequireDatabase();
        var feed = (ListFeed)services.GetRequiredService<IChangeFeed>();
        var sas = SasListing("noise-1");
        ResourceChange[] changes =
        [
            sas,
            sas with { EventId = "noise-2", OperationName = "microsoft.storage/storageaccounts/LISTACCOUNTSAS/action", CallerObjectId = DeliveryPrincipal },
            sas with { EventId = "other-caller", CallerPrincipalId = Guid.NewGuid() },
            sas with { EventId = "other-oid", CallerObjectId = Guid.NewGuid() },
            sas with { EventId = "user-type", CallerPrincipalType = "User" },
            sas with { EventId = "group-type", CallerPrincipalType = "Group" },
            sas with { EventId = "no-type", CallerPrincipalType = null },
            sas with { EventId = "failed", EventType = "Microsoft.Resources.ResourceActionFailure", Status = "Failed" },
            sas with { EventId = "other-account", ResourceUri = "/subscriptions/s/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/stother" },
            sas with { EventId = "other-provider", ResourceUri = $"/subscriptions/s/resourceGroups/rg/providers/Contoso.Storage/storageAccounts/{QueueAccount}" },
            sas with { EventId = "config-list", OperationName = "Microsoft.Web/sites/config/list/action" },
            sas with { EventId = "write", EventType = "Microsoft.Resources.ResourceWriteSuccess", OperationName = "Microsoft.Storage/storageAccounts/write" },
            sas with { EventId = "delete", EventType = "Microsoft.Resources.ResourceDeleteSuccess", OperationName = "Microsoft.Storage/storageAccounts/delete" },
        ];
        foreach (var change in changes)
        {
            feed.Enqueue(Message(change.EventId, change));
        }

        var result = await IngestInNewScopeAsync(services);

        Assert.AreEqual(new ChangeIngestionResult(13, 11, 0, 0, 2), result);
        foreach (var change in changes)
        {
            Assert.AreEqual(!change.EventId.StartsWith("noise-", StringComparison.Ordinal), await ExistsAsync(services, change.EventId), change.EventId);
        }

        Assert.AreEqual(string.Join(',', changes.Select(c => c.EventId)), string.Join(',', feed.Completed.TakeLast(changes.Length)));
    }

    [TestMethod]
    public async Task WithNoDeliveryPrincipalConfiguredTheSasListingIsStored()
    {
        var services = RequireDatabase();
        var feed = (ListFeed)services.GetRequiredService<IChangeFeed>();
        feed.Enqueue(Message("unfiltered", SasListing("unfiltered")));

        ChangeIngestionResult result;
        await using (var scope = services.CreateAsyncScope())
        {
            var ingestion = ActivatorUtilities.CreateInstance<ChangeFeedIngestion>(scope.ServiceProvider, ChangeNoiseRule.None);
            result = await ingestion.IngestBatchAsync(32, TestContext.CancellationToken);
        }

        Assert.AreEqual(new ChangeIngestionResult(1, 1, 0, 0, 0), result);
        Assert.IsTrue(await ExistsAsync(services, "unfiltered"));
    }

    private async Task<ChangeIngestionResult> IngestInNewScopeAsync(ServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ChangeFeedIngestion>().IngestBatchAsync(32, TestContext.CancellationToken);
    }

    private async Task<bool> ExistsAsync(ServiceProvider services, string eventId)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IResourceChangeRecordRepository>().ExistsAsync("topic-noise", eventId, TestContext.CancellationToken);
    }

    private static ResourceChange SasListing(string eventId) =>
        new("topic-noise", eventId, "Microsoft.Resources.ResourceActionSuccess", ChangeNoiseRule.ListAccountSasOperation,
            $"/subscriptions/s/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/{QueueAccount}",
            "Succeeded", DateTimeOffset.UtcNow, DeliveryPrincipal, "ServicePrincipal", null);

    private static ChangeFeedMessage Message(string id, ResourceChange change) => new(id, $"r-{id}", 1, change, ReadOnlyMemory<byte>.Empty);

    private static ServiceProvider RequireDatabase()
    {
        if (s_services is null)
        {
            Assert.Inconclusive("SQL integration tests are off. Set DEVOPSAPP_SQL_TESTS=1 to run them locally.");
        }

        return s_services;
    }

    private static ResourceChangeRecord Record(string eventId) => ResourceChangeRecord.Create(
        "topic-a", eventId, "Microsoft.Resources.ResourceWriteSuccess", "Microsoft.Storage/storageAccounts/write",
        "/subscriptions/s/resourceGroups/rg/providers/x/y", "Succeeded", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null);

    private sealed class TestUser : ICurrentUser
    {
        public int UserId => 1;

        public Guid ObjectId => Guid.Parse("00000000-0000-0000-0000-000000000001");

        public IReadOnlyList<string> Roles => [];
    }

    private sealed class ListFeed : IChangeFeed
    {
        private readonly Queue<ChangeFeedMessage> _messages = new();

        public void Enqueue(ChangeFeedMessage message) => _messages.Enqueue(message);

        public Task<IReadOnlyList<ChangeFeedMessage>> ReceiveAsync(int maxMessages, CancellationToken cancellationToken)
        {
            var batch = new List<ChangeFeedMessage>();
            while (batch.Count < maxMessages && _messages.TryDequeue(out var message))
            {
                batch.Add(message);
            }

            return Task.FromResult<IReadOnlyList<ChangeFeedMessage>>(batch);
        }

        public List<string> Completed { get; } = [];

        public Task CompleteAsync(ChangeFeedMessage message, CancellationToken cancellationToken)
        {
            Completed.Add(message.MessageId);
            return Task.CompletedTask;
        }

        public Task MoveToPoisonAsync(ChangeFeedMessage message, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
