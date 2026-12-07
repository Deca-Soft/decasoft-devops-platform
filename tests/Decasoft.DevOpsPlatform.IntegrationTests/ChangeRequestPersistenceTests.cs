using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// A database per test: ledger rows can't be deleted between tests.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(TestSqlServer.EnabledVariable)]
public sealed class ChangeRequestPersistenceTests
{
    // SQL Server's error for a CHECK or FOREIGN KEY constraint that refused the statement.
    private const int ConstraintViolation = 547;

    // "Updates are not allowed for the append only Ledger table", raised for UPDATE and DELETE alike.
    private const int AppendOnlyRefused = 37359;

    private static readonly Guid Subscription = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly string HashA = new('a', 64);
    private static readonly string HashB = new('b', 64);
    private static readonly DateTimeOffset At = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
    private static readonly ParameterSource[] Parameters = [new("skuName", ParameterProvenance.Person), new("accountName", ParameterProvenance.Person)];

    private ServiceProvider? _services;
    private int _requesterId;
    private int _approverId;
    private int _projectId;
    private int _environmentId;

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
        services.AddPersistence($"{TestSqlServer.ConnectionString};Database=DevopsAppTest_{Guid.NewGuid():N}");
        services.AddScoped<ScopeUser>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<ScopeUser>());
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        // A test database only: production migrations run from a script or bundle, never from code (docs/18).
        await using (var scope = _services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.MigrateAsync(TestContext.CancellationToken);
        }

        _requesterId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), TestContext.CancellationToken));
        _approverId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), TestContext.CancellationToken));
        await AsAsync(_requesterId, async scope =>
        {
            var project = Project.Create(Guid.NewGuid(), "payments", "Payments");
            scope.GetRequiredService<IProjectRepository>().Add(project);
            await scope.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
            var environment = project.AddEnvironment(project.Version, Guid.NewGuid(), "Production", Subscription, "rg-payments");
            scope.GetRequiredService<IProjectEnvironmentRepository>().Add(environment);
            await scope.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
            _projectId = project.Id;
            _environmentId = environment.Id;
        });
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
    public async Task AVersionAddedMeanwhileMakesTheApprovalFail()
    {
        var requestId = await CreateAsync(submit: true);
        await using var approving = _services!.CreateAsyncScope();
        approving.ServiceProvider.GetRequiredService<ScopeUser>().SignIn(_approverId);
        var stale = (await approving.ServiceProvider.GetRequiredService<IChangeRequestRepository>().GetForUpdateAsync(requestId, TestContext.CancellationToken))!;
        stale.Approve(stale.Version, Guid.NewGuid(), _approverId, HashA, At);

        await AsAsync(_requesterId, async scope =>
        {
            var request = (await scope.GetRequiredService<IChangeRequestRepository>().GetForUpdateWithVersionsAsync(requestId, TestContext.CancellationToken))!;
            request.AddVersion(request.Version, Guid.NewGuid(), _requesterId, HashB, Parameters, At);
            await scope.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
        });
        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => approving.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken));

        Assert.AreEqual(PersistenceErrorCodes.ConcurrencyConflict, error.Code);
        var detail = await DetailAsync(requestId);
        Assert.AreEqual($"Draft|2|{HashB}", $"{detail.Summary.Status}|{detail.Summary.VersionCount}|{detail.Versions[^1].BundleHash}");
        Assert.IsEmpty(detail.Decisions, "The stale approval wrote no decision.");
    }

    [TestMethod]
    public async Task TheDatabaseRefusesADecisionByTheRequester()
    {
        var requestId = await CreateAsync(submit: true);

        var byRequester = await Assert.ThrowsExactlyAsync<SqlException>(() => InsertDecisionAsync(requestId, approverUserId: _requesterId, requesterUserId: _requesterId));
        await InsertDecisionAsync(requestId, approverUserId: _approverId, requesterUserId: _requesterId);

        Assert.AreEqual(ConstraintViolation, byRequester.Number);
        Assert.Contains("CK_ChangeRequestDecisions_ApproverIsNotRequester", byRequester.Message);
        Assert.AreEqual(1, await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM [ChangeRequestDecisions]"), "The same statement by another approver is accepted.");
    }

    [TestMethod]
    public async Task TheDatabaseRefusesADecisionWhoseRequesterIsNotTheRequests()
    {
        var requestId = await CreateAsync(submit: true);

        // Otherwise a forged copy of the requester would get past the check constraint.
        var forged = await Assert.ThrowsExactlyAsync<SqlException>(() => InsertDecisionAsync(requestId, approverUserId: _requesterId, requesterUserId: _approverId));

        Assert.AreEqual(ConstraintViolation, forged.Number);
        Assert.Contains("FK_ChangeRequestDecisions_ChangeRequests_ChangeRequestId_RequesterUserId", forged.Message);
    }

    [TestMethod]
    public async Task ASecondOpenRequestForTheSameStackHitsTheUniqueIndex()
    {
        var first = await CreateAsync(instance: "data01");

        var sameName = await Assert.ThrowsExactlyAsync<DomainException>(() => CreateAsync(instance: "data01"));
        var otherCase = await Assert.ThrowsExactlyAsync<DomainException>(() => CreateAsync(instance: "DATA01"));
        await CreateAsync(instance: "data02");

        Assert.AreEqual($"{PersistenceErrorCodes.DuplicateKey}|{PersistenceErrorCodes.DuplicateKey}", $"{sameName.Code}|{otherCase.Code}");
        Assert.AreEqual(2, await CountAsync<ChangeRequest>());
        Assert.AreEqual(1, await ScalarAsync<int>(
            "SELECT COUNT(*) AS [Value] FROM sys.indexes WHERE [name] = N'UX_ChangeRequests_StackKey_Open' AND [is_unique] = 1 AND [has_filter] = 1"));
        Assert.AreNotEqual(0, first);
    }

    [TestMethod]
    [DataRow(ChangeRequestStatus.Cancelled)]
    [DataRow(ChangeRequestStatus.Rejected)]
    public async Task AClosedRequestNoLongerHoldsItsStack(ChangeRequestStatus closed)
    {
        var first = await CreateAsync(submit: true);
        await AsAsync(closed == ChangeRequestStatus.Rejected ? _approverId : _requesterId, async scope =>
        {
            var request = (await scope.GetRequiredService<IChangeRequestRepository>().GetForUpdateAsync(first, TestContext.CancellationToken))!;
            if (closed == ChangeRequestStatus.Rejected)
            {
                request.Reject(request.Version, Guid.NewGuid(), _approverId, HashA, At);
            }
            else
            {
                request.Cancel(request.Version);
            }

            await scope.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
        });

        var second = await CreateAsync();

        Assert.AreEqual($"{closed}|Draft", $"{(await DetailAsync(first)).Summary.Status}|{(await DetailAsync(second)).Summary.Status}");
    }

    [TestMethod]
    public async Task ARepeatedCreationKeyCreatesOneRequest()
    {
        var key = Guid.NewGuid();

        var first = await CreateAsync(creationKey: key);
        var again = await CreateAsync(creationKey: key);

        Assert.AreEqual(first, again);
        Assert.AreEqual(1, await CountAsync<ChangeRequest>());
        Assert.AreEqual(AuditEntry.ChangeRequestCreated, Assert.ContainsSingle(await LedgerAsync()).Action);
    }

    [TestMethod]
    public async Task TheDatabaseRefusesASecondRowWithACreationKeyInEachTable()
    {
        var key = Guid.NewGuid();
        var first = await CreateAsync(instance: "data01", creationKey: key, submit: true);
        var second = await CreateAsync(instance: "data02", submit: true);

        var request = await Assert.ThrowsExactlyAsync<DomainException>(() => AsAsync(_requesterId, scope =>
        {
            scope.GetRequiredService<IChangeRequestRepository>().Add(ChangeRequest.Create(key, _projectId, _environmentId, Stack("data03"), _requesterId));
            return scope.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
        }));
        var versionKey = Guid.NewGuid();
        await ChangeAsync(first, _requesterId, (r, _) => r.AddVersion(r.Version, versionKey, _requesterId, HashB, Parameters, At));
        var version = await Assert.ThrowsExactlyAsync<DomainException>(() => ChangeAsync(second, _requesterId, (r, _) => r.AddVersion(r.Version, versionKey, _requesterId, HashB, Parameters, At)));
        var third = await CreateAsync(instance: "data03", submit: true);
        var decisionKey = Guid.NewGuid();
        await ChangeAsync(second, _approverId, (r, _) => r.Approve(r.Version, decisionKey, _approverId, HashA, At));
        var decision = await Assert.ThrowsExactlyAsync<DomainException>(() => ChangeAsync(third, _approverId, (r, _) => r.Approve(r.Version, decisionKey, _approverId, HashA, At)));

        Assert.AreEqual(
            $"{PersistenceErrorCodes.DuplicateKey}|{PersistenceErrorCodes.DuplicateKey}|{PersistenceErrorCodes.DuplicateKey}",
            $"{request.Code}|{version.Code}|{decision.Code}");
        Assert.AreEqual("3|4|1", $"{await CountAsync<ChangeRequest>()}|{await CountAsync<ChangeRequestVersion>()}|{await CountAsync<ChangeRequestDecision>()}");
    }

    [TestMethod]
    public async Task EachProjectionTranslatesToSql()
    {
        var requestId = await CreateAsync(submit: true);
        await ChangeAsync(requestId, _approverId, (r, _) => r.Approve(r.Version, Guid.NewGuid(), _approverId, HashA, At));
        await ChangeAsync(requestId, _requesterId, (r, _) => r.AddVersion(r.Version, Guid.NewGuid(), _requesterId, HashB, [new ParameterSource("skuName", ParameterProvenance.Person)], At.AddHours(1)), withVersions: true);
        var other = await CreateAsync(instance: "data02");

        var summary = await InScopeAsync<IChangeRequestRepository, ChangeRequestSummaryDto?>(r => r.GetAsync(requestId, ChangeRequestProjections.Summary, TestContext.CancellationToken));
        var listed = await InScopeAsync<IChangeRequestRepository, IReadOnlyList<ChangeRequestSummaryDto>>(r => r.ListByProjectAsync(_projectId, ChangeRequestProjections.Summary, TestContext.CancellationToken));
        var detail = await DetailAsync(requestId);
        var sql = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(db.Set<ChangeRequest>().Select(ChangeRequestProjections.Detail).ToQueryString()));

        Assert.AreEqual(
            $"{requestId}|4|{_projectId}|{_environmentId}|stack-payments-e{_environmentId}-storage-data01|Draft|{_requesterId}|2",
            $"{summary!.ChangeRequestId}|{summary.Version}|{summary.ProjectId}|{summary.EnvironmentId}|{summary.StackName}|{summary.Status}|{summary.RequesterUserId}|{summary.VersionCount}");
        Assert.AreEqual($"{other};{requestId}", string.Join(';', listed.Select(s => s.ChangeRequestId)), "Newest first.");
        Assert.AreEqual(
            $"1|{HashA}|{_requesterId}|{At.AddHours(1)}|accountName:Person,skuName:Person;2|{HashB}|{_requesterId}||skuName:Person",
            string.Join(';', detail.Versions.Select(v => $"{v.Number}|{v.BundleHash}|{v.AuthorUserId}|{v.SupersededAtUtc}|{string.Join(',', v.Parameters.Select(p => $"{p.Name}:{p.Provenance}"))}")));
        Assert.AreEqual($"1|Approved|{_approverId}|{HashA}|{At}", string.Join(';', detail.Decisions.Select(d => $"{d.VersionNumber}|{d.Outcome}|{d.ApproverUserId}|{d.BundleHash}|{d.DecidedAtUtc}")));
        Assert.Contains("[ChangeRequestParameters]", sql, "The nested lists are read by SQL, not evaluated on the client.");
        Assert.Contains("[ChangeRequestDecisions]", sql);
    }

    [TestMethod]
    public async Task ANewVersionOfAnApprovedRequestMarksTheApprovedVersionSupersededOnlyWithEveryVersionLoaded()
    {
        var requestId = await CreateAsync(submit: true);
        await ChangeAsync(requestId, _approverId, (r, _) => r.Approve(r.Version, Guid.NewGuid(), _approverId, HashA, At));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            ChangeAsync(requestId, _requesterId, (r, _) => r.AddVersion(r.Version, Guid.NewGuid(), _requesterId, HashB, Parameters, At.AddHours(1))));
        await ChangeAsync(requestId, _requesterId, (r, _) => r.AddVersion(r.Version, Guid.NewGuid(), _requesterId, HashB, Parameters, At.AddHours(1)), withVersions: true);

        var detail = await DetailAsync(requestId);
        Assert.AreEqual($"{At.AddHours(1)}|", string.Join('|', detail.Versions.Select(v => v.SupersededAtUtc)));
        Assert.AreEqual($"Draft|Approved|{HashA}", $"{detail.Summary.Status}|{Assert.ContainsSingle(detail.Decisions).Outcome}|{detail.Decisions[0].BundleHash}");
    }

    [TestMethod]
    public async Task TheLedgerTakesTheRequestColumnsAndIndexAndTheDecisionsAreAppendOnly()
    {
        var requestId = await CreateAsync(submit: true);
        await AsAsync(_approverId, scope => scope.GetRequiredService<IUnitOfWork>().ExecuteInTransactionAsync(
            async ct =>
            {
                var request = (await scope.GetRequiredService<IChangeRequestRepository>().GetForUpdateAsync(requestId, ct))!;
                var decision = request.Approve(request.Version, Guid.NewGuid(), _approverId, HashA, At);
                await scope.GetRequiredService<IUnitOfWork>().SaveAsync(ct);
                scope.GetRequiredService<IAuditEntryRepository>().Add(AuditEntry.RequestApproved(Guid.NewGuid(), decision, At));
            },
            TestContext.CancellationToken));

        var ledger = await LedgerAsync();
        var columns = await ScalarAsync<int>(
            "SELECT COUNT(*) AS [Value] FROM sys.columns WHERE [object_id] = OBJECT_ID(N'AuditEntries') AND [is_nullable] = 1 AND [name] IN (N'ChangeRequestId', N'ChangeRequestVersion', N'BundleHash')");
        var index = await ScalarAsync<int>(
            "SELECT COUNT(*) AS [Value] FROM sys.indexes WHERE [object_id] = OBJECT_ID(N'AuditEntries') AND [name] = N'IX_AuditEntries_ChangeRequestId_Id' AND [has_filter] = 1");
        var ledgers = await ScalarAsync<int>(
            "SELECT COUNT(*) AS [Value] FROM sys.tables WHERE [name] IN (N'AuditEntries', N'ChangeRequestDecisions') AND [ledger_type_desc] = N'APPEND_ONLY_LEDGER_TABLE'");
        var update = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync("UPDATE [ChangeRequestDecisions] SET [ApproverUserId] = [ApproverUserId];"));
        var delete = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync("DELETE FROM [ChangeRequestDecisions];"));

        Assert.AreEqual(
            $"change_request.created|{_requesterId}|{requestId}||;change_request.version_added|{_requesterId}|{requestId}|1|{HashA};"
            + $"change_request.submitted|{_requesterId}|{requestId}|1|{HashA};change_request.approved|{_approverId}|{requestId}|1|{HashA}",
            string.Join(';', ledger.Select(e => $"{e.Action}|{e.ActorUserId}|{e.ChangeRequestId}|{e.ChangeRequestVersion}|{e.BundleHash}")));
        Assert.AreEqual("3|1|2", $"{columns}|{index}|{ledgers}");
        Assert.AreEqual($"{AppendOnlyRefused}|{AppendOnlyRefused}", $"{update.Number}|{delete.Number}");
        Assert.AreEqual(1, await CountAsync<ChangeRequestDecision>());
    }

    // Creates a request (and, when asked, its first version and its submission) with its audit entries, as a service would:
    // one transaction per command, the command's key looked up first so a retried command changes nothing twice.
    private async Task<int> CreateAsync(string instance = "data01", Guid? creationKey = null, bool submit = false)
    {
        var key = creationKey ?? Guid.NewGuid();
        var requestId = 0;
        await AsAsync(_requesterId, scope =>
        {
            var requests = scope.GetRequiredService<IChangeRequestRepository>();
            var unitOfWork = scope.GetRequiredService<IUnitOfWork>();
            return unitOfWork.ExecuteInTransactionAsync(
                async ct =>
                {
                    if (await requests.GetForUpdateByCreationKeyAsync(key, ct) is { } existing)
                    {
                        requestId = existing.Id;
                        return;
                    }

                    var request = ChangeRequest.Create(key, _projectId, _environmentId, Stack(instance), _requesterId);
                    requests.Add(request);
                    await unitOfWork.SaveAsync(ct);
                    scope.GetRequiredService<IAuditEntryRepository>().Add(AuditEntry.RequestCreated(key, _requesterId, request, At));
                    requestId = request.Id;
                },
                TestContext.CancellationToken);
        });

        if (submit)
        {
            await ChangeAsync(requestId, _requesterId, (r, audit) =>
            {
                r.AddVersion(r.Version, Guid.NewGuid(), _requesterId, HashA, Parameters, At);
                audit.Add(AuditEntry.RequestVersionAdded(Guid.NewGuid(), _requesterId, r, At));
            });
            await ChangeAsync(requestId, _requesterId, (r, audit) =>
            {
                r.Submit(r.Version);
                audit.Add(AuditEntry.RequestSubmitted(Guid.NewGuid(), _requesterId, r, At));
            });
        }

        return requestId;
    }

    private Task ChangeAsync(int requestId, int userId, Action<ChangeRequest, IAuditEntryRepository> change, bool withVersions = false) =>
        AsAsync(userId, async scope =>
        {
            var requests = scope.GetRequiredService<IChangeRequestRepository>();
            var request = withVersions
                ? await requests.GetForUpdateWithVersionsAsync(requestId, TestContext.CancellationToken)
                : await requests.GetForUpdateAsync(requestId, TestContext.CancellationToken);
            change(request!, scope.GetRequiredService<IAuditEntryRepository>());
            await scope.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
        });

    private Task InsertDecisionAsync(int requestId, int approverUserId, int requesterUserId) =>
        InScopeAsync<PlatformDbContext>(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO [ChangeRequestDecisions] ([CreationKey], [ChangeRequestId], [Outcome], [VersionNumber], [BundleHash], [ApproverUserId], [RequesterUserId], [DecidedAtUtc])
            VALUES ({Guid.NewGuid()}, {requestId}, N'Approved', 1, {HashA}, {approverUserId}, {requesterUserId}, {At});
            """,
            TestContext.CancellationToken));

    private Task<ChangeRequestDetailDto> DetailAsync(int requestId) =>
        InScopeAsync<IChangeRequestRepository, ChangeRequestDetailDto>(async r => (await r.GetAsync(requestId, ChangeRequestProjections.Detail, TestContext.CancellationToken))!);

    private StackName Stack(string instance) => StackName.For("payments", _environmentId, "storage", instance);

    private async Task AsAsync(int userId, Func<IServiceProvider, Task> operation)
    {
        await using var scope = _services!.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ScopeUser>().SignIn(userId);
        await operation(scope.ServiceProvider);
    }

    private Task<int> CountAsync<TEntity>()
        where TEntity : class =>
        InScopeAsync<PlatformDbContext, int>(db => db.Set<TEntity>().CountAsync(TestContext.CancellationToken));

    private Task<List<AuditEntry>> LedgerAsync() =>
        InScopeAsync<PlatformDbContext, List<AuditEntry>>(db => db.Set<AuditEntry>().OrderBy(a => a.Id).ToListAsync(TestContext.CancellationToken));

    private Task<T> ScalarAsync<T>(string sql) =>
        InScopeAsync<PlatformDbContext, T>(db => db.Database.SqlQueryRaw<T>(sql).SingleAsync(TestContext.CancellationToken));

    private Task SqlAsync(string sql) =>
        InScopeAsync<PlatformDbContext>(db => db.Database.ExecuteSqlRawAsync(sql, TestContext.CancellationToken));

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

    // Registration runs with no user, as sign-in does; every other operation as the user signed in here.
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
