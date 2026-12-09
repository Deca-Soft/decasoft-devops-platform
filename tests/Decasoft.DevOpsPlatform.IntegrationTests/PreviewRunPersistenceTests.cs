using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// A database per test: ledger rows can't be deleted between tests.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(TestSqlServer.EnabledVariable)]
public sealed partial class PreviewRunPersistenceTests
{
    // SQL Server's error for a CHECK or FOREIGN KEY constraint that refused the statement.
    private const int ConstraintViolation = 547;

    private const string PreviousMigration = "20261207130123_EnvironmentKinds";
    private const string PreviewRunsMigration = "20261207142455_PreviewRuns";

    private static readonly Guid Subscription = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly DateTimeOffset At = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(At);
    private readonly Guid _requesterObjectId = Guid.NewGuid();
    private ServiceProvider? _services;
    private int _requesterId;
    private int _memberId;
    private int _requestId;
    private DeploymentInputs? _inputs;
    private string _bundleHash = string.Empty;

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
        services.AddScoped<ScopeUser>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<ScopeUser>());
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        // A test database only: production migrations run from a script or bundle, never from code (docs/18).
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(TestContext.CancellationToken));

        _requesterId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [], TestContext.CancellationToken));
        await AsAsync(_requesterId, async scope =>
        {
            var unitOfWork = scope.GetRequiredService<IUnitOfWork>();
            var project = Project.Create(Guid.NewGuid(), "payments", "Payments");
            scope.GetRequiredService<IProjectRepository>().Add(project);
            await unitOfWork.SaveAsync(TestContext.CancellationToken);
            var environment = project.AddEnvironment(project.Version, Guid.NewGuid(), "Production", Subscription, "rg-payments", EnvironmentKind.Prod, true);
            scope.GetRequiredService<IProjectEnvironmentRepository>().Add(environment);
            await unitOfWork.SaveAsync(TestContext.CancellationToken);
            var member = project.AddMember(project.Version, Guid.NewGuid(), _requesterObjectId);
            scope.GetRequiredService<IProjectMemberRepository>().Add(member);
            await unitOfWork.SaveAsync(TestContext.CancellationToken);
            _memberId = member.Id;

            var request = ChangeRequest.Create(Guid.NewGuid(), project, environment.Id, BlueprintRegistry.StoragePrivate.Key, "stpayments01", _requesterId);
            scope.GetRequiredService<IChangeRequestRepository>().Add(request);
            await unitOfWork.SaveAsync(TestContext.CancellationToken);

            _inputs = new DeploymentInputs(
                BlueprintRegistry.StoragePrivate.Key,
                BlueprintRegistry.StoragePrivate.Version,
                project.Key,
                environment.Id,
                environment.Name,
                ResourceGroupScope.Create(Subscription, "rg-payments"),
                request.Id,
                new Dictionary<string, string?> { ["accountName"] = "stpayments01", ["sku"] = "Standard_LRS" });
            _bundleHash = new DeploymentScriptGenerator(Scanner()).Generate(PreparedDeployment.Prepare(Gate(), _inputs), StackSettings.Default).Bundle.Sha256;
            request.AddVersion(request.Version, Guid.NewGuid(), _requesterId, _bundleHash, [new("accountName", ParameterProvenance.Person), new("sku", ParameterProvenance.Person)], At);
            await unitOfWork.SaveAsync(TestContext.CancellationToken);
            _requestId = request.Id;
        });
    }

    [TestCleanup]
    public async Task DropDatabaseAsync()
    {
        if (_services is null)
        {
            return;
        }

        await InScopeAsync<PlatformDbContext>(db => db.Database.EnsureDeletedAsync());
        await _services.DisposeAsync();
    }

    [TestMethod]
    public async Task AQueuedRunAndItsAuditEntryAreWrittenTogether()
    {
        var previewRunId = await QueueAsync();

        var ledger = await InScopeAsync<PlatformDbContext, List<AuditEntry>>(db => db.Set<AuditEntry>().OrderBy(a => a.Id).ToListAsync(TestContext.CancellationToken));
        var read = await ReadAsync();

        Assert.AreEqual(
            $"{AuditEntry.ChangeRequestPreviewQueued}|{_requesterId}|{_requestId}|1|{_bundleHash}|{previewRunId}",
            string.Join(';', ledger.Select(e => $"{e.Action}|{e.ActorUserId}|{e.ChangeRequestId}|{e.ChangeRequestVersion}|{e.BundleHash}|{e.PreviewRunId}")));
        Assert.AreEqual($"{previewRunId}|{PreviewRunStatus.Queued}|{_bundleHash}", $"{read!.PreviewRunId}|{read.Status}|{read.BundleHash}");
    }

    [TestMethod]
    public async Task TheSameCommandQueuedTwiceIsOneRowAndOneEntry()
    {
        var key = Guid.NewGuid();

        var first = await QueueAsync(key);
        var second = await QueueAsync(key);

        Assert.AreEqual(first, second);
        Assert.AreEqual("1|1", $"{await CountAsync<PreviewRun>()}|{await CountAsync<AuditEntry>()}");
    }

    // Runs in a scope with no user, as the job does: nothing the job writes needs one.
    [TestMethod]
    public async Task TheJobsClaimAndResultRoundTripAndTheReadTranslates()
    {
        var previewRunId = await QueueAsync();

        var claimKey = Guid.NewGuid();
        var claimed = await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(claimKey, [], TestContext.CancellationToken));
        var retried = await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(claimKey, [], TestContext.CancellationToken));
        var none = await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [previewRunId], TestContext.CancellationToken));
        await InScopeAsync<PreviewRuns>(runs => runs.SucceedAsync(claimed!.PreviewRunId, claimed.Version, new PreviewResult(
        [
            new PredictedChange("/subscriptions/x/resourceGroups/rg-payments/providers/Microsoft.Storage/storageAccounts/stpayments01", PredictedChangeKind.Create, null),
            new PredictedChange("/subscriptions/x/resourceGroups/rg-payments/providers/Microsoft.Storage/storageAccounts/old", PredictedChangeKind.Delete, "Azure text"),
        ]), TestContext.CancellationToken));
        var read = await ReadAsync();

        Assert.AreEqual(previewRunId, claimed!.PreviewRunId);
        Assert.AreEqual(claimed.PreviewRunId, retried!.PreviewRunId, "A retried claim returns the run it took.");
        Assert.IsNull(none, "The pass that took the run never takes it again.");
        Assert.AreEqual($"{PreviewRunStatus.Succeeded}|True|1|1", $"{read!.Status}|{read.HasDelete}|{read.Counts!.Create}|{read.Counts.Delete}");
        Assert.AreEqual(
            "Delete /subscriptions/x/resourceGroups/rg-payments/providers/Microsoft.Storage/storageAccounts/old;Create /subscriptions/x/resourceGroups/rg-payments/providers/Microsoft.Storage/storageAccounts/stpayments01",
            string.Join(';', read.Changes.Select(c => $"{c.Kind} {c.ResourceId}")));
    }

    [TestMethod]
    public async Task ARunTakenAndNeverFinishedReadsAndIsStoredAsInterruptedOnceItExpires()
    {
        await QueueAsync();
        await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken));

        _time.Advance(PreviewRun.Timeout);
        var read = await ReadAsync();
        var next = await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken));

        Assert.AreEqual($"{PreviewRunStatus.NotFinished}|{PreviewNotFinishedReasons.Interrupted}", $"{read!.Status}|{read.FailureCode}");
        Assert.IsNull(next);
        var stored = await InScopeAsync<PlatformDbContext, PreviewRun>(db => db.Set<PreviewRun>().SingleAsync(TestContext.CancellationToken));
        Assert.AreEqual($"{PreviewRunStatus.NotFinished}|{PreviewNotFinishedReasons.Interrupted}", $"{stored.Status}|{stored.FailureCode}");
    }

    [TestMethod]
    public async Task TheClaimTakesAnOrphanedRunningRunAgainBeforeItsExpiryButNeverOneItsOwnPassSkips()
    {
        var previewRunId = await QueueAsync();
        var stopped = await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken));
        _time.Advance(TimeSpan.FromMinutes(1));

        var skipped = await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [previewRunId], TestContext.CancellationToken));
        var retakeKey = Guid.NewGuid();
        var retaken = await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(retakeKey, [], TestContext.CancellationToken));
        var late = await Assert.ThrowsExactlyAsync<DomainException>(() => InScopeAsync<PreviewRuns>(runs =>
            runs.SucceedAsync(previewRunId, stopped!.Version, new PreviewResult([]), TestContext.CancellationToken)));

        var stored = await InScopeAsync<PlatformDbContext, PreviewRun>(db => db.Set<PreviewRun>().SingleAsync(TestContext.CancellationToken));
        Assert.IsNull(skipped);
        Assert.AreEqual($"{previewRunId}|{stopped!.Version + 1}|{stopped.ExpiresAtUtc}", $"{retaken!.PreviewRunId}|{retaken.Version}|{retaken.ExpiresAtUtc}");
        Assert.AreEqual(PreviewErrorCodes.VersionConflict, late.Code);
        Assert.AreEqual(
            $"{PreviewRunStatus.Running}|{retakeKey}|{At.AddMinutes(1)}|{retaken.Version}",
            $"{stored.Status}|{stored.ClaimKey}|{stored.StartedAtUtc}|{stored.Version}");
    }

    [TestMethod]
    public async Task TheClaimLeavesARunWithLessThanAMinuteLeftAndTheEarliestOpenExpiryNamesIt()
    {
        var empty = await InScopeAsync<PreviewRuns, DateTimeOffset?>(runs => runs.GetEarliestOpenExpiryAsync(TestContext.CancellationToken));
        await QueueAsync();
        _time.Advance(PreviewRun.Timeout - TimeSpan.FromSeconds(59));

        var claimed = await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken));
        var firstExpiry = await InScopeAsync<PreviewRuns, DateTimeOffset?>(runs => runs.GetEarliestOpenExpiryAsync(TestContext.CancellationToken));

        Assert.IsNull(empty);
        Assert.IsNull(claimed);
        Assert.AreEqual(At + PreviewRun.Timeout, firstExpiry);
        var stored = await InScopeAsync<PlatformDbContext, PreviewRun>(db => db.Set<PreviewRun>().SingleAsync(TestContext.CancellationToken));
        Assert.AreEqual(PreviewRunStatus.Queued, stored.Status);
    }

    [TestMethod]
    public async Task TheDatabaseRefusesAzureMessageTextAsAnErrorCode()
    {
        var previewRunId = await QueueAsync();

        var text = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync(
            $"UPDATE [PreviewRuns] SET [AzureErrorCode] = 'The value of s3cr3t is invalid' WHERE [Id] = {previewRunId};"));
        await SqlAsync($"UPDATE [PreviewRuns] SET [AzureErrorCode] = 'InvalidTemplateDeployment' WHERE [Id] = {previewRunId};");

        Assert.AreEqual(ConstraintViolation, text.Number);
        Assert.Contains("CK_PreviewRuns_AzureErrorCode", text.Message);
    }

    [TestMethod]
    public async Task TheDatabaseRefusesARunForABundleHashTheVersionDoesNotHave()
    {
        var other = new string('b', 64);

        var error = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync(
            $"""
            INSERT INTO [PreviewRuns] ([CreationKey], [ChangeRequestId], [VersionNumber], [BundleHash], [RequestedByUserId], [Status], [QueuedAtUtc], [ExpiresAtUtc],
                [Deployment], [CreateCount], [DeleteCount], [DeployCount], [IgnoreCount], [ModifyCount], [NoChangeCount], [UnsupportedCount], [UnknownCount],
                [HasDelete], [ChangesOmitted], [Version])
            VALUES (NEWID(), {_requestId}, 1, '{other}', {_requesterId}, N'Queued', SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), N'x', 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
            """));

        Assert.AreEqual(ConstraintViolation, error.Number);
        Assert.Contains("FK_PreviewRuns_ChangeRequestVersions_ChangeRequestId_VersionNumber_BundleHash", error.Message);
    }

    [TestMethod]
    public async Task TheMigrationComesDownWithARunRecordedAndGoesUpAgain()
    {
        await QueueAsync();

        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(PreviousMigration, TestContext.CancellationToken));
        var tablesDown = await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM sys.tables WHERE [name] IN (N'PreviewRuns', N'PreviewRunChanges')");
        var columnsDown = await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM sys.columns WHERE [object_id] = OBJECT_ID(N'AuditEntries') AND [name] = N'PreviewRunId'");
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(TestContext.CancellationToken));
        var again = await QueueAsync();

        Assert.AreEqual("0|0", $"{tablesDown}|{columnsDown}");
        Assert.AreEqual(again, (await ReadAsync())!.PreviewRunId);
        Assert.AreEqual(2, await CountAsync<AuditEntry>(), "The ledger kept the first entry through the round trip.");
    }

    [TestMethod]
    public async Task ARemovedMemberNoLongerReadsTheRequestsPreview()
    {
        await QueueAsync();
        var before = await ReadAsync();

        await InScopeAsync<IServiceProvider>(async scope =>
        {
            var members = scope.GetRequiredService<IProjectMemberRepository>();
            members.Remove((await members.GetForUpdateAsync(_memberId, TestContext.CancellationToken))!);
            await scope.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
        });
        var error = await Assert.ThrowsExactlyAsync<DomainException>(ReadAsync);

        Assert.IsNotNull(before);
        Assert.AreEqual($"{PreviewErrorCodes.RequestNotFound}|{DomainErrorKind.NotFound}", $"{error.Code}|{error.Kind}");
    }

    [TestMethod]
    public async Task QueueingAgainWhileTheVersionsRunIsOpenReturnsThatRun()
    {
        var first = await QueueAsync();

        var second = await QueueAsync();

        Assert.AreEqual(first, second);
        Assert.AreEqual("1|1", $"{await CountAsync<PreviewRun>()}|{await CountAsync<AuditEntry>()}");
    }

    [TestMethod]
    public async Task ExpiredRunsReachTheirFinalStatusWhenTheJobLooksForWork()
    {
        var running = await QueueAsync();
        await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken));
        _time.Advance(PreviewRun.Timeout);
        var queued = await QueueAsync();
        _time.Advance(PreviewRun.Timeout);
        var current = await QueueAsync();

        var claimed = await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken));

        var stored = await InScopeAsync<PlatformDbContext, List<PreviewRun>>(db => db.Set<PreviewRun>().OrderBy(r => r.Id).ToListAsync(TestContext.CancellationToken));
        Assert.AreEqual(current, claimed!.PreviewRunId);
        Assert.AreEqual(
            $"{running} {PreviewRunStatus.NotFinished} {PreviewNotFinishedReasons.Interrupted};{queued} {PreviewRunStatus.NotFinished} {PreviewNotFinishedReasons.NotStarted};{current} {PreviewRunStatus.Running} ",
            string.Join(';', stored.Select(r => $"{r.Id} {r.Status} {r.FailureCode}")));
    }

    // Both callers have read that the version has no open run before either inserts.
    [TestMethod]
    public async Task TwoQueuesOfOneVersionAtOnceMakeOneRunAndBothGetItsId()
    {
        var meeting = new Meeting(2);

        var ids = await Task.WhenAll(QueueAsync(meeting: meeting), QueueAsync(meeting: meeting));

        Assert.AreEqual(ids[0], ids[1]);
        Assert.AreEqual("1|1", $"{await CountAsync<PreviewRun>()}|{await CountAsync<AuditEntry>()}");
    }

    [TestMethod]
    public async Task AnExpiredOpenRunDoesNotKeepItsVersionFromBeingQueuedAgain()
    {
        var expired = await QueueAsync();
        _time.Advance(PreviewRun.Timeout);

        var again = await QueueAsync();

        var stored = await InScopeAsync<PlatformDbContext, List<PreviewRun>>(db => db.Set<PreviewRun>().OrderBy(r => r.Id).ToListAsync(TestContext.CancellationToken));
        Assert.AreEqual(
            $"{expired} {PreviewRunStatus.NotFinished} {PreviewNotFinishedReasons.NotStarted};{again} {PreviewRunStatus.Queued} ",
            string.Join(';', stored.Select(r => $"{r.Id} {r.Status} {r.FailureCode}")));
        Assert.AreEqual(2, await CountAsync<AuditEntry>());
    }

    [TestMethod]
    public async Task TheJobFinishesARunThatExpiredWhenNobodyQueuesItsVersionAgain()
    {
        var expired = await QueueAsync();
        _time.Advance(PreviewRun.Timeout);

        var claimed = await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken));

        var stored = await InScopeAsync<PlatformDbContext, PreviewRun>(db => db.Set<PreviewRun>().SingleAsync(TestContext.CancellationToken));
        Assert.IsNull(claimed);
        Assert.AreEqual($"{expired} {PreviewRunStatus.NotFinished} {PreviewNotFinishedReasons.NotStarted}", $"{stored.Id} {stored.Status} {stored.FailureCode}");
    }

    [TestMethod]
    public async Task TheOpenIndexMigrationComesDownWithAnOpenRunAndGoesUpAgain()
    {
        var first = await QueueAsync();

        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(PreviewRunsMigration, TestContext.CancellationToken));
        var down = await IndexesAsync("UX_PreviewRuns_OpenPerVersion", "IX_PreviewRuns_Open", "IX_PreviewRuns_Queued");
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(TestContext.CancellationToken));
        var up = await IndexesAsync("UX_PreviewRuns_OpenPerVersion", "IX_PreviewRuns_Open", "IX_PreviewRuns_Queued");
        var again = await QueueAsync();

        Assert.AreEqual("0|0|1", down);
        Assert.AreEqual("1|1|0", up);
        Assert.AreEqual(first, again, "The open run survived the round trip and still answers a second queue.");
    }

    // SQL Server gives a batch's IDENTITY values in no promised order, so the order the result was stored in can't be relied on.
    [TestMethod]
    public async Task DeletesAreReadFirstWhateverOrderTheirRowsWereGiven()
    {
        await QueueAsync();
        var claimed = await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken));
        var changes = Enumerable.Range(0, 40)
            .Select(n => new PredictedChange($"/subscriptions/x/resourceGroups/rg-payments/providers/Microsoft.Web/sites/create{n:D2}", PredictedChangeKind.Create, null))
            .Concat(Enumerable.Range(0, 5).Select(n => new PredictedChange($"/subscriptions/x/resourceGroups/rg-payments/providers/Microsoft.Web/sites/delete{n}", PredictedChangeKind.Delete, null)))
            .ToList();

        await InScopeAsync<PreviewRuns>(runs => runs.SucceedAsync(claimed!.PreviewRunId, claimed.Version, new PreviewResult(changes), TestContext.CancellationToken));
        // A delete row given the highest id of all, as a batch insert may.
        await SqlAsync($"INSERT INTO [PreviewRunChanges] ([PreviewRunId], [Kind], [ResourceId]) VALUES ({claimed!.PreviewRunId}, N'Delete', N'/subscriptions/x/resourceGroups/rg-payments/providers/Microsoft.Web/sites/delete5');");
        var read = await ReadAsync();

        Assert.HasCount(46, read!.Changes);
        Assert.AreEqual("Delete,Delete,Delete,Delete,Delete,Delete,Create", string.Join(',', read.Changes.Take(7).Select(c => c.Kind)));
    }

    private static SecretScanner Scanner() => new(CanarySet.None, TimeProvider.System);

    private static TemplateGate Gate() => new(Scanner());

    private async Task<int> QueueAsync(Guid? key = null, Meeting? meeting = null)
    {
        await using var scope = _services!.CreateAsyncScope();
        return await Service(scope.ServiceProvider, meeting).QueueAsync(new QueuePreviewCommand(_requestId, 1, key ?? Guid.NewGuid()), _inputs!, StackSettings.Default, TestContext.CancellationToken);
    }

    private async Task<string> IndexesAsync(params string[] names)
    {
        var counts = new List<int>();
        foreach (var name in names)
        {
            counts.Add(await ScalarAsync<int>($"SELECT COUNT(*) AS [Value] FROM sys.indexes WHERE [object_id] = OBJECT_ID(N'PreviewRuns') AND [name] = N'{name}'"));
        }

        return string.Join('|', counts);
    }

    private async Task<PreviewRunDto?> ReadAsync()
    {
        await using var scope = _services!.CreateAsyncScope();
        return await Service(scope.ServiceProvider).GetLatestAsync(_requestId, 1, TestContext.CancellationToken);
    }

    // The service as a page would get it, with the token's roles deciding (the Entra check is the WebTests').
    private RequestPreviews Service(IServiceProvider scope, Meeting? meeting = null)
    {
        var user = new RequesterUser(_requesterId, _requesterObjectId);
        var authorizer = new RoleAuthorizer(user);
        var runs = scope.GetRequiredService<IPreviewRunRepository>();
        return new RequestPreviews(
            meeting is null ? runs : new MeetingRuns(runs, meeting),
            scope.GetRequiredService<IChangeRequestRepository>(),
            scope.GetRequiredService<IProjectEnvironmentRepository>(),
            scope.GetRequiredService<IAuditEntryRepository>(),
            scope.GetRequiredService<IUnitOfWork>(),
            Gate(),
            new NoTrigger(),
            authorizer,
            new RoleGuard(authorizer, user),
            new VisibleScopeResolver(user),
            user,
            scope.GetRequiredService<Application.Notifications.RequestNotifications>(),
            scope.GetRequiredService<Application.Requests.IRequestEventPublisher>(),
            _time);
    }

    private Task<int> CountAsync<TEntity>()
        where TEntity : class =>
        InScopeAsync<PlatformDbContext, int>(db => db.Set<TEntity>().CountAsync(TestContext.CancellationToken));

    private Task<T> ScalarAsync<T>(string sql) =>
        InScopeAsync<PlatformDbContext, T>(db => db.Database.SqlQueryRaw<T>(sql).SingleAsync(TestContext.CancellationToken));

    private Task SqlAsync(string sql) =>
        InScopeAsync<PlatformDbContext>(db => db.Database.ExecuteSqlRawAsync(sql, TestContext.CancellationToken));

    private async Task AsAsync(int userId, Func<IServiceProvider, Task> operation)
    {
        await using var scope = _services!.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ScopeUser>().SignIn(userId);
        await operation(scope.ServiceProvider);
    }

    private async Task<TResult> InScopeAsync<TService, TResult>(Func<TService, Task<TResult>> operation)
        where TService : notnull
    {
        await using var scope = _services!.CreateAsyncScope();
        return await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private async Task InScopeAsync<TService>(Func<TService, Task> operation)
        where TService : notnull =>
        await InScopeAsync<TService, bool>(async service =>
        {
            await operation(service);
            return true;
        });

    private sealed class RequesterUser(int userId, Guid objectId) : ICurrentUser
    {
        public int UserId => userId;

        public Guid ObjectId => objectId;

        public IReadOnlyList<string> Roles { get; } = [AppRoles.Requester];
    }

    private sealed class RoleGuard(IAuthorizer authorizer, ICurrentUser user) : IActionGuard
    {
        public Task<IReadOnlyList<string>> DemandAsync(AppAction action, CancellationToken cancellationToken) =>
            authorizer.IsAllowed(action) ? Task.FromResult(user.Roles) : throw new InvalidOperationException($"{action} is not allowed.");
    }

    // Every caller waits here until all of them arrived.
    private sealed class Meeting(int callers)
    {
        private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;

        public Task ArriveAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _arrived) == callers)
            {
                _all.TrySetResult();
            }

            return _all.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        }
    }

    // The real repository, with each caller held at the per-person count, which comes after the version's open run was read.
    private sealed class MeetingRuns(IPreviewRunRepository inner, Meeting meeting) : IPreviewRunRepository
    {
        public void Add(PreviewRun run) => inner.Add(run);

        public Task<PreviewRun?> GetForUpdateAsync(int previewRunId, CancellationToken cancellationToken) => inner.GetForUpdateAsync(previewRunId, cancellationToken);

        public Task<PreviewRun?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) => inner.GetForUpdateByCreationKeyAsync(creationKey, cancellationToken);

        public Task<PreviewRun?> GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken) => inner.GetForUpdateByClaimKeyAsync(claimKey, cancellationToken);

        public Task<PreviewRun?> GetOpenForVersionForUpdateAsync(int changeRequestId, int versionNumber, CancellationToken cancellationToken) =>
            inner.GetOpenForVersionForUpdateAsync(changeRequestId, versionNumber, cancellationToken);

        public Task<PreviewRun?> GetNextToTakeForUpdateAsync(DateTimeOffset nowUtc, IReadOnlyCollection<int> skippedRunIds, CancellationToken cancellationToken) =>
            inner.GetNextToTakeForUpdateAsync(nowUtc, skippedRunIds, cancellationToken);

        public Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) => inner.GetEarliestOpenExpiryAsync(cancellationToken);

        public Task<IReadOnlyList<PreviewRun>> ListExpiredOpenForUpdateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
            inner.ListExpiredOpenForUpdateAsync(nowUtc, cancellationToken);

        public async Task<int> CountOpenRequestedByAsync(int requestedByUserId, DateTimeOffset nowUtc, CancellationToken cancellationToken)
        {
            var count = await inner.CountOpenRequestedByAsync(requestedByUserId, nowUtc, cancellationToken);
            await meeting.ArriveAsync(cancellationToken);
            return count;
        }

        public Task<TResult?> GetLatestForVersionAsync<TResult>(int changeRequestId, int versionNumber, Expression<Func<PreviewRun, TResult>> selector, CancellationToken cancellationToken) =>
            inner.GetLatestForVersionAsync(changeRequestId, versionNumber, selector, cancellationToken);

        public Task<IReadOnlyList<TResult>> ListLatestForVersionsAsync<TResult>(
            IReadOnlyDictionary<int, int> versionNumberByRequestId, Expression<Func<PreviewRun, TResult>> selector, CancellationToken cancellationToken) =>
            inner.ListLatestForVersionsAsync(versionNumberByRequestId, selector, cancellationToken);
    }

    private sealed class NoTrigger : IPreviewQueueTrigger
    {
        public void RequestRun()
        {
        }
    }

    // Registration runs with no user, as sign-in does; the job's steps too.
    private sealed class ScopeUser : ICurrentUser
    {
        private int? _userId;

        public int UserId => _userId ?? throw NoUser();

        public Guid ObjectId => throw NoUser();

        public IReadOnlyList<string> Roles => throw NoUser();

        public void SignIn(int userId) => _userId = userId;

        private static InvalidOperationException NoUser() => new("No user is signed in to this scope.");
    }
}
