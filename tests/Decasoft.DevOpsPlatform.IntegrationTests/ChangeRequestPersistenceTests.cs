using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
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

    private const string DecisionVersionForeignKey = "FK_ChangeRequestDecisions_ChangeRequestVersions_ChangeRequestId_VersionNumber_BundleHash";

    private static readonly Guid Subscription = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly string HashA = new('a', 64);
    private static readonly string HashB = new('b', 64);
    private static readonly string HashC = new('c', 64);
    private static readonly DateTimeOffset At = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
    private static readonly ParameterSource[] Parameters = [new("skuName", ParameterProvenance.Person), new("accountName", ParameterProvenance.Person)];

    private ServiceProvider? _services;
    private int _requesterId;
    private int _approverId;
    private Project? _project;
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
        services.AddTestStepUpEvidence();
        services.AddPersistence($"{TestSqlServer.ConnectionString};Database=DevopsAppTest_{Guid.NewGuid():N}");
        services.AddScoped<ScopeUser>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<ScopeUser>());
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        // A test database only: production migrations run from a script or bundle, never from code (docs/18).
        await using (var scope = _services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.MigrateAsync(TestContext.CancellationToken);
        }

        _requesterId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [], TestContext.CancellationToken));
        _approverId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [], TestContext.CancellationToken));
        await AsAsync(_requesterId, async scope =>
        {
            var project = Project.Create(Guid.NewGuid(), "payments", "Payments");
            scope.GetRequiredService<IProjectRepository>().Add(project);
            await scope.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
            var environment = project.AddEnvironment(project.Version, Guid.NewGuid(), "Production", Subscription, "rg-payments", EnvironmentKind.Prod, true);
            scope.GetRequiredService<IProjectEnvironmentRepository>().Add(environment);
            await scope.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
            _project = project;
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
        stale.Approve(stale.Version, Guid.NewGuid(), _approverId, HashA, isProduction: false, At);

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
    public async Task TheDatabaseRefusesADecisionOnAVersionOrBundleTheRequestDoesNotHave()
    {
        var requestId = await CreateAsync(submit: true);

        var missingVersion = await Assert.ThrowsExactlyAsync<SqlException>(() => InsertDecisionAsync(requestId, _approverId, _requesterId, versionNumber: 2));
        var wrongHash = await Assert.ThrowsExactlyAsync<SqlException>(() => InsertDecisionAsync(requestId, _approverId, _requesterId, bundleHash: HashB));
        await InsertDecisionAsync(requestId, _approverId, _requesterId);

        Assert.AreEqual($"{ConstraintViolation}|{ConstraintViolation}", $"{missingVersion.Number}|{wrongHash.Number}");
        Assert.Contains(DecisionVersionForeignKey, missingVersion.Message);
        Assert.Contains(DecisionVersionForeignKey, wrongHash.Message);
        Assert.AreEqual(1, await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM [ChangeRequestDecisions]"), "The decision on the real version and its hash is accepted.");
    }

    [TestMethod]
    public async Task TheDatabaseRefusesARequestWhoseRequesterIsNotItsCreator()
    {
        var error = await Assert.ThrowsExactlyAsync<DbUpdateException>(() => AsAsync(_approverId, scope =>
        {
            scope.GetRequiredService<IChangeRequestRepository>().Add(ChangeRequest.Create(Guid.NewGuid(), _project!, _environmentId, "storage", "data01", _requesterId));
            return scope.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
        }));

        var refused = Assert.IsInstanceOfType<SqlException>(error.InnerException);
        Assert.AreEqual(ConstraintViolation, refused.Number);
        Assert.Contains("CK_ChangeRequests_RequesterIsCreator", refused.Message);
        Assert.AreEqual(0, await CountAsync<ChangeRequest>());
    }

    [TestMethod]
    public async Task TheDatabaseRefusesARequestWhoseEnvironmentBelongsToAnotherProject()
    {
        Project? other = null;
        await AsAsync(_requesterId, async scope =>
        {
            other = Project.Create(Guid.NewGuid(), "billing", "Billing");
            scope.GetRequiredService<IProjectRepository>().Add(other);
            await scope.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
        });

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => AsAsync(_requesterId, scope =>
        {
            scope.GetRequiredService<IChangeRequestRepository>().Add(ChangeRequest.Create(Guid.NewGuid(), other!, _environmentId, "storage", "data01", _requesterId));
            return scope.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
        }));

        Assert.AreEqual($"{ChangeRequestErrorCodes.EnvironmentNotFound}|{DomainErrorKind.NotFound}", $"{error.Code}|{error.Kind}", "The foreign key refused it and the refusal reads as not found (DOP-100).");
        Assert.AreEqual(0, await CountAsync<ChangeRequest>());
    }

    // The columns compare case-insensitively; only the canonical lower-case form keeps an upper-cased copy from matching a hash.
    [TestMethod]
    public async Task EveryBundleHashColumnRefusesAnUpperCasedHash()
    {
        var requestId = await CreateAsync(submit: true);
        var upper = HashA.ToUpperInvariant();

        var decision = await Assert.ThrowsExactlyAsync<SqlException>(() => InsertDecisionAsync(requestId, _approverId, _requesterId, bundleHash: upper));
        var version = await Assert.ThrowsExactlyAsync<SqlException>(() => InScopeAsync<PlatformDbContext>(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO [ChangeRequestVersions] ([ChangeRequestId], [CreationKey], [Number], [BundleHash], [AuthorUserId], [CreatedAtUtc])
            VALUES ({requestId}, {Guid.NewGuid()}, 2, {upper}, {_requesterId}, {At});
            """,
            TestContext.CancellationToken)));
        var latest = await Assert.ThrowsExactlyAsync<SqlException>(() => InScopeAsync<PlatformDbContext>(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE [ChangeRequests] SET [LatestBundleHash] = {upper} WHERE [Id] = {requestId};",
            TestContext.CancellationToken)));
        var audit = await Assert.ThrowsExactlyAsync<SqlException>(() => InScopeAsync<PlatformDbContext>(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO [AuditEntries] ([CreationKey], [Action], [OccurredAtUtc], [ChangeRequestId], [ChangeRequestVersion], [BundleHash])
            VALUES ({Guid.NewGuid()}, N'request.approved', {At}, {requestId}, 1, {upper});
            """,
            TestContext.CancellationToken)));
        await InsertDecisionAsync(requestId, _approverId, _requesterId);

        Assert.AreEqual($"{ConstraintViolation}|{ConstraintViolation}|{ConstraintViolation}|{ConstraintViolation}", $"{decision.Number}|{version.Number}|{latest.Number}|{audit.Number}");
        Assert.Contains("CK_ChangeRequestDecisions_BundleHash", decision.Message);
        Assert.Contains("CK_ChangeRequestVersions_BundleHash", version.Message);
        Assert.Contains("CK_ChangeRequests_LatestBundleHash", latest.Message);
        Assert.Contains("CK_AuditEntries_BundleHash", audit.Message);
        Assert.AreEqual(1, await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM [ChangeRequestDecisions]"), "The same decision with the hash as stored is accepted.");
    }

    // EF reads a name it doesn't know back as 0, and the default collation would take "draft" for "Draft".
    [TestMethod]
    public async Task TheDatabaseRefusesAStatusOutcomeOrProvenanceItDoesNotKnowOrInAnotherCase()
    {
        var requestId = await CreateAsync(submit: true);
        var versionId = await ScalarAsync<int>($"SELECT [Id] AS [Value] FROM [ChangeRequestVersions] WHERE [ChangeRequestId] = {requestId}");

        (string Constraint, SqlException Error)[] refused =
        [
            ("CK_ChangeRequests_Status", await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync($"UPDATE [ChangeRequests] SET [Status] = N'Archived' WHERE [Id] = {requestId};"))),
            ("CK_ChangeRequests_Status", await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync($"UPDATE [ChangeRequests] SET [Status] = N'submitted' WHERE [Id] = {requestId};"))),
            ("CK_ChangeRequestDecisions_Outcome", await Assert.ThrowsExactlyAsync<SqlException>(() => InsertDecisionAsync(requestId, _approverId, _requesterId, outcome: "Maybe"))),
            ("CK_ChangeRequestDecisions_Outcome", await Assert.ThrowsExactlyAsync<SqlException>(() => InsertDecisionAsync(requestId, _approverId, _requesterId, outcome: "approved"))),
            ("CK_ChangeRequestParameters_Provenance", await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync($"INSERT INTO [ChangeRequestParameters] ([ChangeRequestVersionId], [Name], [Provenance]) VALUES ({versionId}, N'location', N'Guess');"))),
            ("CK_ChangeRequestParameters_Provenance", await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync($"INSERT INTO [ChangeRequestParameters] ([ChangeRequestVersionId], [Name], [Provenance]) VALUES ({versionId}, N'location', N'person');"))),
        ];
        var secondApproverId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [], TestContext.CancellationToken));
        var approvers = new Queue<int>([_approverId, secondApproverId]);
        foreach (var status in Enum.GetNames<ChangeRequestStatus>())
        {
            await SqlAsync($"UPDATE [ChangeRequests] SET [Status] = N'{status}' WHERE [Id] = {requestId};");
        }

        foreach (var outcome in Enum.GetNames<ChangeRequestOutcome>())
        {
            await InsertDecisionAsync(requestId, approvers.Dequeue(), _requesterId, outcome: outcome);
        }

        await SqlAsync($"INSERT INTO [ChangeRequestParameters] ([ChangeRequestVersionId], [Name], [Provenance]) VALUES ({versionId}, N'location', N'{nameof(ParameterProvenance.Person)}');");

        foreach (var (constraint, error) in refused)
        {
            Assert.AreEqual(ConstraintViolation, error.Number);
            Assert.Contains(constraint, error.Message);
        }

        Assert.AreEqual(
            $"{Enum.GetNames<ChangeRequestStatus>()[^1]}|{Enum.GetNames<ChangeRequestOutcome>().Length}",
            $"{await ScalarAsync<string>($"SELECT [Status] AS [Value] FROM [ChangeRequests] WHERE [Id] = {requestId}")}|{await CountAsync<ChangeRequestDecision>()}",
            "Every name the domain has is accepted.");
    }

    [TestMethod]
    [DataRow(ChangeRequestStatus.Draft, true)]
    [DataRow(ChangeRequestStatus.Submitted, true)]
    [DataRow(ChangeRequestStatus.Approved, true)]
    [DataRow(ChangeRequestStatus.Rejected, false)]
    [DataRow(ChangeRequestStatus.Cancelled, false)]
    [DataRow(ChangeRequestStatus.Run, false)]
    [DataRow(ChangeRequestStatus.Verified, false)]
    [DataRow(ChangeRequestStatus.Failed, false)]
    public async Task OnlyARequestInAnOpenStatusHoldsItsEnvironment(ChangeRequestStatus status, bool open)
    {
        var requestId = await CreateAsync(submit: status is not (ChangeRequestStatus.Draft or ChangeRequestStatus.Cancelled));
        switch (status)
        {
            case ChangeRequestStatus.Approved:
                await ChangeAsync(requestId, _approverId, (r, _) => r.Approve(r.Version, Guid.NewGuid(), _approverId, HashA, isProduction: false, At));
                break;
            case ChangeRequestStatus.Run:
                await ChangeAsync(requestId, _approverId, (r, _) => r.Approve(r.Version, Guid.NewGuid(), _approverId, HashA, isProduction: false, At));
                await ChangeAsync(requestId, _requesterId, (r, _) => r.MarkRun(r.Version, Guid.NewGuid(), _requesterId, approvals: 1, isProduction: false, At));
                break;
            case ChangeRequestStatus.Verified or ChangeRequestStatus.Failed:
                await ChangeAsync(requestId, _approverId, (r, _) => r.Approve(r.Version, Guid.NewGuid(), _approverId, HashA, isProduction: false, At));
                await ChangeAsync(requestId, _requesterId, (r, _) => r.MarkRun(r.Version, Guid.NewGuid(), _requesterId, approvals: 1, isProduction: false, At));
                await ChangeAsync(requestId, _requesterId, (r, _) => (status == ChangeRequestStatus.Verified ? (Action<int>)r.MarkVerified : r.MarkFailed)(r.Version));
                break;
            case ChangeRequestStatus.Rejected:
                await ChangeAsync(requestId, _approverId, (r, _) => r.Reject(r.Version, Guid.NewGuid(), _approverId, HashA, isProduction: false, At));
                break;
            case ChangeRequestStatus.Cancelled:
                await ChangeAsync(requestId, _requesterId, (r, _) => r.Cancel(r.Version));
                break;
        }

        var here = await InScopeAsync<IChangeRequestRepository, bool>(r => r.AnyOpenInEnvironmentAsync(_environmentId, TestContext.CancellationToken));
        var elsewhere = await InScopeAsync<IChangeRequestRepository, bool>(r => r.AnyOpenInEnvironmentAsync(_environmentId + 1, TestContext.CancellationToken));

        Assert.AreEqual($"{status}|{open}|False", $"{(await DetailAsync(requestId)).Summary.Status}|{here}|{elsewhere}");
    }

    [TestMethod]
    public async Task TheDetailReadsEachChildRowOnce()
    {
        var requestId = await CreateAsync(submit: true);
        await ChangeAsync(requestId, _approverId, (r, _) => r.Approve(r.Version, Guid.NewGuid(), _approverId, HashA, isProduction: false, At));
        await ChangeAsync(requestId, _requesterId, (r, _) => r.AddVersion(r.Version, Guid.NewGuid(), _requesterId, HashB, Parameters, At), withVersions: true);
        await ChangeAsync(requestId, _requesterId, (r, _) => r.Submit(r.Version));
        await ChangeAsync(requestId, _approverId, (r, _) => r.Approve(r.Version, Guid.NewGuid(), _approverId, HashB, isProduction: false, At));
        await ChangeAsync(requestId, _requesterId, (r, _) => r.AddVersion(r.Version, Guid.NewGuid(), _requesterId, HashC, Parameters, At), withVersions: true);
        await ChangeAsync(requestId, _requesterId, (r, _) => r.Submit(r.Version));
        await ChangeAsync(requestId, _approverId, (r, _) => r.Reject(r.Version, Guid.NewGuid(), _approverId, HashC, isProduction: false, At));
        await using var scope = _services!.CreateAsyncScope();
        var connection = (SqlConnection)scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.GetDbConnection();
        connection.StatisticsEnabled = true;

        var detail = (await scope.ServiceProvider.GetRequiredService<IChangeRequestRepository>().GetAsync(requestId, ChangeRequestProjections.Detail, TestContext.CancellationToken))!;

        var rows = Assert.IsInstanceOfType<long>(connection.RetrieveStatistics()["SelectRows"]);
        Assert.AreEqual("3|6|3", $"{detail.Versions.Count}|{detail.Versions.Sum(v => v.Parameters.Count)}|{detail.Decisions.Count}");
        Assert.IsLessThanOrEqualTo(1 + 3 + 6 + 3, rows, "One row for the request and for each version, parameter and decision: versions and decisions don't multiply.");
    }

    [TestMethod]
    public async Task TheDetailListsMoreDecisionsThanTheVersionCap()
    {
        var requestId = await CreateAsync(submit: true);
        var count = ChangeRequest.MaxVersions + 1;
        // One approver decides once per version (DOP-100), so the decisions are spread over versions the domain's cap wouldn't allow.
        await InScopeAsync<PlatformDbContext>(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO [ChangeRequestVersions] ([ChangeRequestId], [CreationKey], [Number], [BundleHash], [AuthorUserId], [CreatedAtUtc])
            SELECT TOP ({count - 1}) {requestId}, NEWID(), 1 + ROW_NUMBER() OVER (ORDER BY [object_id]), {HashA}, {_requesterId}, {At} FROM sys.all_objects;
            """,
            TestContext.CancellationToken));
        await InScopeAsync<PlatformDbContext>(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO [ChangeRequestDecisions] ([CreationKey], [ChangeRequestId], [Outcome], [VersionNumber], [BundleHash], [ApproverUserId], [RequesterUserId], [DecidedAtUtc])
            SELECT NEWID(), {requestId}, N'Approved', [Number], {HashA}, {_approverId}, {_requesterId}, {At} FROM [ChangeRequestVersions] WHERE [ChangeRequestId] = {requestId};
            """,
            TestContext.CancellationToken));

        var detail = await DetailAsync(requestId);

        Assert.HasCount(count, detail.Decisions, "Production takes two approvals per version (DOP-100): decisions have their own cap.");
    }

    [TestMethod]
    public async Task AReadSelectorThatReturnsAnEntityIsRejected()
    {
        var requestId = await CreateAsync(submit: true);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            InScopeAsync<IChangeRequestRepository, ChangeRequest?>(r => r.GetAsync(requestId, request => request, TestContext.CancellationToken)));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            InScopeAsync<IChangeRequestRepository, object?>(r => r.GetAsync<object?>(requestId, request => new { Versions = request.Versions.ToList() }, TestContext.CancellationToken)));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            InScopeAsync<IChangeRequestRepository, IReadOnlyList<object>>(r => r.ListByProjectAsync<object>(_projectId, request => new { Request = request }, TestContext.CancellationToken)));
    }

    [TestMethod]
    [DataRow(ChangeRequestStatus.Submitted)]
    [DataRow(ChangeRequestStatus.Approved)]
    public async Task ASubmittedOrApprovedRequestHoldsItsStack(ChangeRequestStatus holding)
    {
        var first = await CreateAsync(submit: true);
        if (holding == ChangeRequestStatus.Approved)
        {
            await ChangeAsync(first, _approverId, (r, _) => r.Approve(r.Version, Guid.NewGuid(), _approverId, HashA, isProduction: false, At));
        }

        var second = await Assert.ThrowsExactlyAsync<DomainException>(() => CreateAsync());

        Assert.AreEqual(PersistenceErrorCodes.DuplicateKey, second.Code);
        Assert.AreEqual($"{holding}|1", $"{(await DetailAsync(first)).Summary.Status}|{await CountAsync<ChangeRequest>()}");
    }

    [TestMethod]
    public async Task TheMigrationComesDownWithADecisionRecordedAndGoesUpAgain()
    {
        var requestId = await CreateAsync(submit: true);
        await ChangeAsync(requestId, _approverId, (r, _) => r.Approve(r.Version, Guid.NewGuid(), _approverId, HashA, isProduction: false, At));

        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync("20261207031430_SharedGroups", TestContext.CancellationToken));
        var tablesDown = await ScalarAsync<int>(
            "SELECT COUNT(*) AS [Value] FROM sys.tables WHERE [name] IN (N'ChangeRequests', N'ChangeRequestsHistory', N'ChangeRequestVersions', N'ChangeRequestParameters', N'ChangeRequestDecisions')");
        var columnsDown = await ScalarAsync<int>(
            "SELECT COUNT(*) AS [Value] FROM sys.columns WHERE [object_id] = OBJECT_ID(N'AuditEntries') AND [name] IN (N'ChangeRequestId', N'ChangeRequestVersion', N'BundleHash')");
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(TestContext.CancellationToken));
        var again = await CreateAsync(submit: true);

        Assert.AreEqual("0|0", $"{tablesDown}|{columnsDown}");
        Assert.AreEqual(ChangeRequestStatus.Submitted, (await DetailAsync(again)).Summary.Status);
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
        Assert.AreEqual("EnvironmentId,StackKey", await ScalarAsync<string>(
            """
            SELECT STRING_AGG(c.[name], N',') WITHIN GROUP (ORDER BY ic.[key_ordinal]) AS [Value]
            FROM sys.indexes i
            JOIN sys.index_columns ic ON ic.[object_id] = i.[object_id] AND ic.[index_id] = i.[index_id]
            JOIN sys.columns c ON c.[object_id] = ic.[object_id] AND c.[column_id] = ic.[column_id]
            WHERE i.[name] = N'UX_ChangeRequests_EnvironmentId_StackKey_Open' AND i.[is_unique] = 1 AND i.[has_filter] = 1
            """));
        Assert.AreNotEqual(0, first);
    }

    [TestMethod]
    [DataRow(ChangeRequestStatus.Cancelled)]
    [DataRow(ChangeRequestStatus.Rejected)]
    [DataRow(ChangeRequestStatus.Run)]
    public async Task AClosedRequestNoLongerHoldsItsStack(ChangeRequestStatus closed)
    {
        var first = await CreateAsync(submit: true);
        if (closed == ChangeRequestStatus.Run)
        {
            await ChangeAsync(first, _approverId, (r, _) => r.Approve(r.Version, Guid.NewGuid(), _approverId, HashA, isProduction: false, At));
        }

        await AsAsync(closed == ChangeRequestStatus.Rejected ? _approverId : _requesterId, async scope =>
        {
            var request = (await scope.GetRequiredService<IChangeRequestRepository>().GetForUpdateAsync(first, TestContext.CancellationToken))!;
            switch (closed)
            {
                case ChangeRequestStatus.Rejected:
                    request.Reject(request.Version, Guid.NewGuid(), _approverId, HashA, isProduction: false, At);
                    break;
                case ChangeRequestStatus.Run:
                    request.MarkRun(request.Version, Guid.NewGuid(), _requesterId, approvals: 1, isProduction: false, At);
                    break;
                default:
                    request.Cancel(request.Version);
                    break;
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
            scope.GetRequiredService<IChangeRequestRepository>().Add(ChangeRequest.Create(key, _project!, _environmentId, "storage", "data03", _requesterId));
            return scope.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
        }));
        var versionKey = Guid.NewGuid();
        await ChangeAsync(first, _requesterId, (r, _) => r.AddVersion(r.Version, versionKey, _requesterId, HashB, Parameters, At));
        var version = await Assert.ThrowsExactlyAsync<DomainException>(() => ChangeAsync(second, _requesterId, (r, _) => r.AddVersion(r.Version, versionKey, _requesterId, HashB, Parameters, At)));
        var third = await CreateAsync(instance: "data03", submit: true);
        var decisionKey = Guid.NewGuid();
        await ChangeAsync(second, _approverId, (r, _) => r.Approve(r.Version, decisionKey, _approverId, HashA, isProduction: false, At));
        var decision = await Assert.ThrowsExactlyAsync<DomainException>(() => ChangeAsync(third, _approverId, (r, _) => r.Approve(r.Version, decisionKey, _approverId, HashA, isProduction: false, At)));

        Assert.AreEqual(
            $"{PersistenceErrorCodes.DuplicateKey}|{PersistenceErrorCodes.DuplicateKey}|{PersistenceErrorCodes.DuplicateKey}",
            $"{request.Code}|{version.Code}|{decision.Code}");
        Assert.AreEqual("3|4|1", $"{await CountAsync<ChangeRequest>()}|{await CountAsync<ChangeRequestVersion>()}|{await CountAsync<ChangeRequestDecision>()}");
    }

    [TestMethod]
    public async Task EachProjectionTranslatesToSql()
    {
        var requestId = await CreateAsync(submit: true);
        await ChangeAsync(requestId, _approverId, (r, _) => r.Approve(r.Version, Guid.NewGuid(), _approverId, HashA, isProduction: false, At));
        await ChangeAsync(requestId, _requesterId, (r, _) => r.AddVersion(r.Version, Guid.NewGuid(), _requesterId, HashB, [new ParameterSource("skuName", ParameterProvenance.Person)], At.AddHours(1)), withVersions: true);
        var other = await CreateAsync(instance: "data02");

        var summary = await InScopeAsync<IChangeRequestRepository, ChangeRequestSummaryDto?>(r => r.GetAsync(requestId, ChangeRequestProjections.Summary, TestContext.CancellationToken));
        var listed = await InScopeAsync<IChangeRequestRepository, IReadOnlyList<ChangeRequestSummaryDto>>(r => r.ListByProjectAsync(_projectId, ChangeRequestProjections.Summary, TestContext.CancellationToken));
        var detail = await DetailAsync(requestId);
        var sql = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(db.Set<ChangeRequest>().Select(ChangeRequestProjections.Detail).ToQueryString()));

        Assert.AreEqual(
            $"{requestId}|4|{_projectId}|{_environmentId}|stack-payments.e{_environmentId}.storage.data01|Draft|{_requesterId}|2",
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
        await ChangeAsync(requestId, _approverId, (r, _) => r.Approve(r.Version, Guid.NewGuid(), _approverId, HashA, isProduction: false, At));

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
                var decision = request.Approve(request.Version, Guid.NewGuid(), _approverId, HashA, isProduction: false, At);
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

                    var request = ChangeRequest.Create(key, _project!, _environmentId, "storage", instance, _requesterId);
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

    private Task InsertDecisionAsync(int requestId, int approverUserId, int requesterUserId, int versionNumber = 1, string? bundleHash = null, string outcome = nameof(ChangeRequestOutcome.Approved)) =>
        InScopeAsync<PlatformDbContext>(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO [ChangeRequestDecisions] ([CreationKey], [ChangeRequestId], [Outcome], [VersionNumber], [BundleHash], [ApproverUserId], [RequesterUserId], [DecidedAtUtc])
            VALUES ({Guid.NewGuid()}, {requestId}, {outcome}, {versionNumber}, {bundleHash ?? HashA}, {approverUserId}, {requesterUserId}, {At});
            """,
            TestContext.CancellationToken));

    private Task<ChangeRequestDetailDto> DetailAsync(int requestId) =>
        InScopeAsync<IChangeRequestRepository, ChangeRequestDetailDto>(async r => (await r.GetAsync(requestId, ChangeRequestProjections.Detail, TestContext.CancellationToken))!);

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
