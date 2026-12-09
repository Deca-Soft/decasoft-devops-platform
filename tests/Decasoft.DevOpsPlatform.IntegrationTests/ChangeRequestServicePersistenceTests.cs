using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Azure.Executions;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Projects;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Azure.Verifications;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Application.Azure.Names;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(TestSqlServer.EnabledVariable)]
public sealed partial class ChangeRequestServicePersistenceTests
{
    private const int ConstraintViolation = 547;
    private const int DuplicateKeyInUniqueIndex = 2601;

    private static readonly Guid Subscription = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly DateTimeOffset At = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(At);
    private readonly Dictionary<int, Guid> _objectIds = [];
    private readonly LostCommitAnswer _commits = new();
    private readonly RacingInsert _racingChain = new();
    private readonly AgentLimits _limits = new();
    private readonly AzureNow _azureNow = new();
    private readonly RecordedDeployments _deployments = new();
    private readonly ScriptedNameCheck _names = new();
    private ServiceProvider? _services;
    private int _requesterId;
    private int _approverId;
    private int _secondApproverId;
    private int _adminId;
    private int _outsiderId;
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
        services.ConfigureDbContext<PlatformDbContext>(options => options.AddInterceptors(_failingInsert, _commits, _racingChain));
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton(_ => _limits);
        services.AddScoped<ScopeUser>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<ScopeUser>());
        services.AddScoped<IJobActor>(sp => sp.GetRequiredService<ScopeUser>());
        services.AddSingleton<IPreviewQueueTrigger>(_wakes);
        services.AddSingleton<IRunVerificationReader>(new RefusedVerificationReader());
        services.AddSingleton<IPreviewService>(_azureNow);
        services.AddSingleton<IDeploymentExecutor>(_deployments);
        services.AddSingleton<IAzureNameCheck>(_names);
        services.AddSingleton<IEntraDirectory>(new WebTests.EntitledEntraDirectory());
        services.AddSingleton(new EntraCheckSettings(Application: null));
        services.AddSingleton<IInventorySyncTrigger>(new NoScans());
        services.AddSingleton(new InventoryConfiguredGroups([]));
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        // A test database only: production migrations run from a script or bundle, never from code (docs/18).
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(TestContext.CancellationToken));

        _requesterId = await RegisterAsync();
        _approverId = await RegisterAsync();
        _secondApproverId = await RegisterAsync();
        _adminId = await RegisterAsync();
        _outsiderId = await RegisterAsync();
        _projectId = await AsAsync<ProjectAdministration, int>(_adminId, [AppRoles.Admin], s => s.CreateProjectAsync(new(Guid.NewGuid(), "billing", "Billing"), TestContext.CancellationToken));
        _environmentId = await AsAsync<ProjectAdministration, int>(_adminId, [AppRoles.Admin], s => s.AddEnvironmentAsync(
            new(Guid.NewGuid(), _projectId, 0, "dev", Subscription, "rg-billing-dev", EnvironmentKind.Dev, IsProduction: false), TestContext.CancellationToken));
        await AsAsync<ProjectAdministration, int>(_adminId, [AppRoles.Admin], s => s.AddMemberAsync(new(Guid.NewGuid(), _projectId, 1, _objectIds[_requesterId]), TestContext.CancellationToken));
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
    public async Task EachStateChangeWritesExactlyOneAuditRowWithItsCommandKey()
    {
        var seen = new List<string>();
        var before = await AuditCountAsync();
        async Task Step(string name, Guid key, Func<Task> command)
        {
            await command();
            var entries = await LedgerAsync();
            seen.Add($"{name}:{entries.Count - before}:{entries.Count(e => e.CreationKey == key)}:{entries[^1].Action}");
            before = entries.Count;
        }

        var createKey = Guid.NewGuid();
        var requestId = 0;
        await Step("create", createKey, async () => requestId = await CreateAsync(createKey));
        var versionKey = Guid.NewGuid();
        await Step("version", versionKey, () => AddVersionAsync(requestId, versionKey));
        await SucceededPreviewAsync(requestId);
        var submitKey = Guid.NewGuid();
        await Step("submit", submitKey, () => DraftsAsync(_requesterId, async s => await s.SubmitAsync(new(submitKey, requestId, await VersionOfAsync(requestId)), TestContext.CancellationToken)));
        var approveKey = Guid.NewGuid();
        await Step("approve", approveKey, () => DecideAsync(_approverId, requestId, approveKey, approve: true));
        var cancelKey = Guid.NewGuid();
        await Step("cancel", cancelKey, () => DraftsAsync(_requesterId, async s => await s.CancelAsync(new(cancelKey, requestId, await VersionOfAsync(requestId)), TestContext.CancellationToken)));
        var rejected = await SubmittedAsync("stbilling02");
        before = await AuditCountAsync();
        var rejectKey = Guid.NewGuid();
        await Step("reject", rejectKey, () => DecideAsync(_approverId, rejected, rejectKey, approve: false));

        Assert.AreEqual(
            string.Join(';', $"create:1:1:{AuditEntry.ChangeRequestCreated}", $"version:1:1:{AuditEntry.ChangeRequestVersionAdded}", $"submit:1:1:{AuditEntry.ChangeRequestSubmitted}",
                $"approve:1:1:{AuditEntry.ChangeRequestApproved}", $"cancel:1:1:{AuditEntry.ChangeRequestCancelled}", $"reject:1:1:{AuditEntry.ChangeRequestRejected}"),
            string.Join(';', seen));
        Assert.AreEqual($"{ChangeRequestStatus.Cancelled}|{ChangeRequestStatus.Rejected}", $"{(await DetailAsync(requestId)).Summary.Status}|{(await DetailAsync(rejected)).Summary.Status}");
    }

    [TestMethod]
    public async Task AnAuditEntryThatCanNotBeWrittenUndoesTheChangeItRecords()
    {
        var requestId = await SubmittedAsync();
        var usedKey = (await LedgerAsync())[^1].CreationKey;
        var environmentVersion = await EnvironmentVersionAsync();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => CreateAsync(usedKey, instanceName: "stbilling02"));

        Assert.AreEqual(PersistenceErrorCodes.DuplicateKey, error.Code);
        Assert.AreEqual(1, await InScopeAsync<PlatformDbContext, int>(db => db.Set<ChangeRequest>().CountAsync(TestContext.CancellationToken)), "The request rolled back with its entry.");
        Assert.AreEqual(environmentVersion, await EnvironmentVersionAsync(), "So did the environment's version.");
        Assert.AreNotEqual(0, requestId);
    }

    [TestMethod]
    public async Task AProductionRequestNeedsTwoApprovalsFromTwoDifferentApproversWhoDidNotRequestIt()
    {
        await MakeProductionAsync();
        var requestId = await SubmittedAsync();

        var byRequester = await CodeAsync(() => DecideAsync(_requesterId, requestId, Guid.NewGuid(), approve: true, roles: [AppRoles.Requester, AppRoles.Approver]));
        await DecideAsync(_approverId, requestId, Guid.NewGuid(), approve: true);
        var afterFirst = await DetailAsync(requestId);
        var again = await CodeAsync(() => DecideAsync(_approverId, requestId, Guid.NewGuid(), approve: true));
        await DecideAsync(_secondApproverId, requestId, Guid.NewGuid(), approve: true, roles: [AppRoles.BackupApprover]);
        var detail = await DetailAsync(requestId);

        Assert.AreEqual($"{ChangeRequestErrorCodes.ApproverIsRequester}|{ChangeRequestErrorCodes.ApproverAlreadyDecided}", $"{byRequester}|{again}");
        Assert.AreEqual("Submitted|True", $"{afterFirst.Summary.Status}|{afterFirst.Summary.AwaitingSecondApproval}");
        Assert.AreEqual("Approved|False", $"{detail.Summary.Status}|{detail.Summary.AwaitingSecondApproval}");
        var hash = detail.Versions.Single().BundleHash;
        Assert.AreEqual($"{_approverId}|1|{hash}|True;{_secondApproverId}|1|{hash}|True", string.Join(';', detail.Decisions.Select(d => $"{d.ApproverUserId}|{d.VersionNumber}|{d.BundleHash}|{d.ProductionRuleApplied}")));
    }

    [TestMethod]
    public async Task TheDatabaseRefusesASecondDecisionByOneApproverOnAVersionAndARequesterAsTheFirstApprover()
    {
        await MakeProductionAsync();
        var requestId = await SubmittedAsync();
        await DecideAsync(_approverId, requestId, Guid.NewGuid(), approve: true);
        var hash = (await DetailAsync(requestId)).Versions.Single().BundleHash;

        var twice = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync(
            $"INSERT INTO [ChangeRequestDecisions] ([CreationKey], [ChangeRequestId], [Outcome], [VersionNumber], [BundleHash], [ApproverUserId], [RequesterUserId], [DecidedAtUtc], [ProductionRuleApplied]) "
            + $"VALUES ('{Guid.NewGuid()}', {requestId}, N'Approved', 1, '{hash}', {_approverId}, {_requesterId}, SYSUTCDATETIME(), 1)"));
        var requesterFirst = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync(
            $"UPDATE [ChangeRequests] SET [FirstApproverUserId] = [RequesterUserId] WHERE [Id] = {requestId}"));
        var notSubmitted = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync(
            $"UPDATE [ChangeRequests] SET [Status] = N'Approved' WHERE [Id] = {requestId}"));

        Assert.AreEqual(DuplicateKeyInUniqueIndex, twice.Number);
        Assert.Contains("UX_ChangeRequestDecisions_ChangeRequestId_VersionNumber_ApproverUserId", twice.Message);
        Assert.AreEqual($"{ConstraintViolation}|{ConstraintViolation}", $"{requesterFirst.Number}|{notSubmitted.Number}");
        Assert.Contains("CK_ChangeRequests_FirstApproverIsNotRequester", requesterFirst.Message);
        Assert.Contains("CK_ChangeRequests_FirstApproverOnlyWhileSubmitted", notSubmitted.Message);
    }

    [TestMethod]
    public async Task ARequestCreatedAfterAnEnvironmentEditCheckedForOpenRequestsMakesTheEditFail()
    {
        var requestId = 0;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(async () =>
        {
            await using var scope = _services!.CreateAsyncScope();
            SignIn(scope.ServiceProvider, _adminId, [AppRoles.Admin]);
            var racing = new HookedRequests(scope.ServiceProvider.GetRequiredService<IChangeRequestRepository>())
            {
                AfterOpenCheck = async () => requestId = await CreateAsync(Guid.NewGuid()),
            };
            var administration = ActivatorUtilities.CreateInstance<ProjectAdministration>(scope.ServiceProvider, (IChangeRequestRepository)racing);
            await administration.ChangeEnvironmentAsync(
                new(Guid.NewGuid(), _environmentId, 0, "dev", Subscription, "rg-billing-elsewhere", EnvironmentKind.Dev, IsProduction: false), TestContext.CancellationToken);
        });

        Assert.AreEqual($"{PersistenceErrorCodes.ConcurrencyConflict}|{DomainErrorKind.Conflict}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual("rg-billing-dev", await InScopeAsync<PlatformDbContext, string>(db =>
            db.Set<ProjectEnvironment>().Where(e => e.Id == _environmentId).Select(e => e.ResourceGroup).SingleAsync(TestContext.CancellationToken)));
        Assert.AreEqual(ChangeRequestStatus.Draft, (await DetailAsync(requestId)).Summary.Status, "The request stays open in the group it was made for.");
    }

    [TestMethod]
    public async Task AVersionAddedByAnotherSessionMeanwhileMakesTheAddAConflictThatLeavesNoTrace()
    {
        var requestId = await CreateAsync(Guid.NewGuid());
        var otherKey = Guid.NewGuid();
        var mineKey = Guid.NewGuid();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(async () =>
        {
            await using var scope = _services!.CreateAsyncScope();
            SignIn(scope.ServiceProvider, _requesterId, [AppRoles.Requester]);
            var racing = new HookedRequests(scope.ServiceProvider.GetRequiredService<IChangeRequestRepository>())
            {
                AfterLoadWithVersions = () => AddVersionAsync(requestId, otherKey),
            };
            var drafts = ActivatorUtilities.CreateInstance<ChangeRequestDrafts>(scope.ServiceProvider, (IChangeRequestRepository)racing);
            await drafts.AddVersionAsync(new(mineKey, requestId, 0), Inputs(requestId, sku: "Standard_ZRS"), StackSettings.Default, TestContext.CancellationToken);
        });

        var ledger = await LedgerAsync();
        Assert.AreEqual(DomainErrorKind.Conflict, error.Kind, error.Code);
        Assert.AreEqual(1, (await DetailAsync(requestId)).Summary.VersionCount);
        Assert.AreEqual("1|0", $"{ledger.Count(e => e.CreationKey == otherKey)}|{ledger.Count(e => e.CreationKey == mineKey)}");
    }

    [TestMethod]
    public async Task TheListsAndTheDetailShowOnlyWhatTheCallersScopeSees()
    {
        await MakeProductionAsync();
        var waiting = await SubmittedAsync();
        var approvedOnce = await SubmittedAsync("stbilling02");
        await DecideAsync(_approverId, approvedOnce, Guid.NewGuid(), approve: true);
        var draft = await CreateAsync(Guid.NewGuid(), "stbilling03");

        var mine = await DraftsAsync(_requesterId, s => s.ListMineAsync(TestContext.CancellationToken));
        var inbox = await ApprovalsAsync(_approverId, s => s.ListAwaitingDecisionAsync(TestContext.CancellationToken));
        var secondInbox = await ApprovalsAsync(_secondApproverId, s => s.ListAwaitingDecisionAsync(TestContext.CancellationToken));
        var outsider = await CodeAsync(() => DraftsAsync(_outsiderId, s => s.GetAsync(waiting, TestContext.CancellationToken)));
        var viewer = await CodeAsync(() => DraftsAsync(_requesterId, s => s.GetAsync(waiting, TestContext.CancellationToken), [AppRoles.Viewer]));
        var outsiderList = await DraftsAsync(_outsiderId, s => s.ListMineAsync(TestContext.CancellationToken));

        Assert.AreEqual($"{draft},{approvedOnce},{waiting}", string.Join(',', mine.Requests.Select(r => r.ChangeRequestId)));
        Assert.IsTrue(mine.Requests.All(r => r.Origin == ChangeRequestOrigin.Form));
        Assert.AreEqual($"{waiting}", string.Join(',', inbox.Requests.Select(r => r.ChangeRequestId)));
        Assert.AreEqual($"{waiting}:False,{approvedOnce}:True", string.Join(',', secondInbox.Requests.Select(r => $"{r.ChangeRequestId}:{r.AwaitingSecondApproval}")));
        Assert.AreEqual($"{ChangeRequestErrorCodes.NotFound}|{ChangeRequestErrorCodes.NotFound}", $"{outsider}|{viewer}");
        Assert.IsEmpty(outsiderList.Requests);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ARequestWhoseRunWasVerifiedOrFailedFreesItsStackForANewRequest(bool verified)
    {
        var requestId = await SubmittedAsync();
        await DecideAsync(_approverId, requestId, Guid.NewGuid(), approve: true);
        await ChangeAsync(requestId, r => r.MarkRun(r.Version, Guid.NewGuid(), _requesterId, approvals: 1, isProduction: false, At));
        await ChangeAsync(requestId, r =>
        {
            if (verified)
            {
                r.MarkVerified(r.Version);
            }
            else
            {
                r.MarkFailed(r.Version);
            }
        });

        var next = await CreateAsync(Guid.NewGuid());

        Assert.AreEqual(verified ? ChangeRequestStatus.Verified : ChangeRequestStatus.Failed, (await DetailAsync(requestId)).Summary.Status);
        Assert.AreEqual(ChangeRequestStatus.Draft, (await DetailAsync(next)).Summary.Status);
    }

    [TestMethod]
    public async Task AnEnvironmentWhoseRequestWasApprovedOnceCanNotBeMadeProductionWhileTheRequestIsOpen()
    {
        var requestId = await SubmittedAsync();
        await DecideAsync(_approverId, requestId, Guid.NewGuid(), approve: true);

        var refusal = await OutcomeAsync(MakeProductionAsync);

        var detail = await DetailAsync(requestId);
        Assert.AreEqual(ProjectErrorCodes.EnvironmentHasOpenChangeRequests, refusal);
        Assert.AreEqual("Approved|1|False", $"{detail.Summary.Status}|{detail.Decisions.Count}|{await IsProductionAsync()}");
    }

    // The interleaving that let one approval stand in production: the decision reads the environment, the Admin marks it
    // production and commits, then the decision commits.
    [TestMethod]
    public async Task AnApprovalAndAnAdminMarkingTheEnvironmentProductionAtTheSameMomentLeaveNoProductionRequestApprovedOnce()
    {
        var requestId = await SubmittedAsync();
        var detail = await DetailAsync(requestId);
        var admin = string.Empty;

        await AsUserAsync(_approverId, [AppRoles.Approver], async services =>
        {
            var racing = new HookedEnvironments(services.GetRequiredService<IProjectEnvironmentRepository>()) { AfterLoad = async () => admin = await OutcomeAsync(MakeProductionAsync) };
            var approvals = ActivatorUtilities.CreateInstance<ChangeRequestApprovals>(services, (IProjectEnvironmentRepository)racing);
            var command = new DecideRequestCommand(Guid.NewGuid(), requestId, detail.Summary.Version, detail.Versions[^1].BundleHash);
            services.GetRequiredService<TestStepUpEvidence>().VerifyFor(command, _time.GetUtcNow());
            await approvals.ApproveAsync(command, TestContext.CancellationToken);
        });

        var after = await DetailAsync(requestId);
        Assert.AreEqual(ProjectErrorCodes.EnvironmentHasOpenChangeRequests, admin);
        Assert.AreEqual("Approved|False|False", $"{after.Summary.Status}|{after.Decisions.Single().ProductionRuleApplied}|{await IsProductionAsync()}");
    }

    [TestMethod]
    public async Task TwoRequestsCreatedAtTheSameMomentOnDifferentStacksOfOneEnvironmentAreBothMade()
    {
        var versionBefore = await EnvironmentVersionAsync();
        var other = 0;
        var mine = 0;

        await AsUserAsync(_requesterId, [AppRoles.Requester], async services =>
        {
            var racing = new HookedEnvironments(services.GetRequiredService<IProjectEnvironmentRepository>()) { AfterLoad = async () => other = await CreateAsync(Guid.NewGuid(), "stbilling02") };
            var drafts = ActivatorUtilities.CreateInstance<ChangeRequestDrafts>(services, (IProjectEnvironmentRepository)racing);
            mine = await drafts.CreateAsync(new(Guid.NewGuid(), _environmentId, BlueprintRegistry.StoragePrivate.Key, "stbilling01"), TestContext.CancellationToken);
        });

        Assert.AreEqual("Draft|Draft", $"{(await DetailAsync(mine)).Summary.Status}|{(await DetailAsync(other)).Summary.Status}");
        Assert.AreEqual($"{versionBefore + 2}||", await InScopeAsync<PlatformDbContext, string>(db => db.Set<ProjectEnvironment>()
            .Where(e => e.Id == _environmentId).Select(e => $"{e.Version}|{e.ModifiedByUserId}|{e.ModifiedAtUtc}").SingleAsync(TestContext.CancellationToken)),
            "Holding the environment for a request is not an edit of it: no requester is stamped as its last editor.");
    }

    [TestMethod]
    public async Task ARequestForAnEnvironmentRemovedAfterTheCreateReadItIsRefusedAsEnvironmentNotFound()
    {
        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => AsUserAsync(_requesterId, [AppRoles.Requester], async services =>
        {
            var racing = new HookedEnvironments(services.GetRequiredService<IProjectEnvironmentRepository>()) { AfterLoad = RemoveEnvironmentAsync };
            var drafts = ActivatorUtilities.CreateInstance<ChangeRequestDrafts>(services, (IProjectEnvironmentRepository)racing);
            await drafts.CreateAsync(new(Guid.NewGuid(), _environmentId, BlueprintRegistry.StoragePrivate.Key, "stbilling01"), TestContext.CancellationToken);
        }));

        Assert.AreEqual($"{ChangeRequestErrorCodes.EnvironmentNotFound}|{DomainErrorKind.NotFound}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual("0|0", await InScopeAsync<PlatformDbContext, string>(async db =>
            $"{await db.Set<ChangeRequest>().CountAsync(TestContext.CancellationToken)}|{await db.Set<ProjectEnvironment>().CountAsync(TestContext.CancellationToken)}"));
    }

    [TestMethod]
    public async Task ACommandKeyReusedByAnotherCommandOrForAnotherStackIsRefused()
    {
        var createKey = Guid.NewGuid();
        var requestId = await CreateAsync(createKey);
        await AddVersionAsync(requestId, Guid.NewGuid());
        await SucceededPreviewAsync(requestId);
        var submitKey = Guid.NewGuid();
        await DraftsAsync(_requesterId, async s => await s.SubmitAsync(new(submitKey, requestId, await VersionOfAsync(requestId)), TestContext.CancellationToken));
        var auditBefore = await AuditCountAsync();

        var cancel = await OutcomeAsync(() => DraftsAsync(_requesterId, async s => await s.CancelAsync(new(submitKey, requestId, await VersionOfAsync(requestId)), TestContext.CancellationToken)));
        var reject = await OutcomeAsync(() => DecideAsync(_approverId, requestId, submitKey, approve: false));
        var create = await OutcomeAsync(() => CreateAsync(createKey, "stbilling02"));

        Assert.AreEqual(string.Join('|', Enumerable.Repeat(ChangeRequestErrorCodes.CreationKeyInUse, 3)), $"{cancel}|{reject}|{create}");
        Assert.AreEqual($"{ChangeRequestStatus.Submitted}|{auditBefore}", $"{(await DetailAsync(requestId)).Summary.Status}|{await AuditCountAsync()}");
    }

    [TestMethod]
    public async Task AnAdminCancelsTheApprovedRequestOfARemovedMemberAndTheLedgerNamesTheAdmin()
    {
        var requestId = await SubmittedAsync();
        await DecideAsync(_approverId, requestId, Guid.NewGuid(), approve: true);
        await SqlAsync($"DELETE FROM [ProjectMembers] WHERE [MemberObjectId] = '{_objectIds[_requesterId]}'");
        var key = Guid.NewGuid();

        await DraftsAsync(_adminId, async s => await s.CancelAsync(new(key, requestId, await VersionOfAsync(requestId)), TestContext.CancellationToken), [AppRoles.Admin]);
        var next = await DraftsAsync(_outsiderId, s => s.CreateAsync(new(Guid.NewGuid(), _environmentId, BlueprintRegistry.StoragePrivate.Key, "stbilling01"), TestContext.CancellationToken), [AppRoles.Admin]);

        var entry = (await LedgerAsync()).Single(e => e.CreationKey == key);
        Assert.AreEqual($"{AuditEntry.ChangeRequestCancelled}|{_adminId}|{requestId}", $"{entry.Action}|{entry.ActorUserId}|{entry.ChangeRequestId}");
        Assert.AreEqual($"{ChangeRequestStatus.Cancelled}|{ChangeRequestStatus.Draft}", $"{(await DetailAsync(requestId)).Summary.Status}|{(await DetailAsync(next)).Summary.Status}");
    }

    private async Task RemoveEnvironmentAsync()
    {
        var version = await EnvironmentVersionAsync();
        await AsAsync<ProjectAdministration, bool>(_adminId, [AppRoles.Admin], async s =>
        {
            await s.RemoveEnvironmentAsync(new(Guid.NewGuid(), _environmentId, version), TestContext.CancellationToken);
            return true;
        });
    }

    private Task<bool> IsProductionAsync() =>
        InScopeAsync<PlatformDbContext, bool>(db => db.Set<ProjectEnvironment>().Where(e => e.Id == _environmentId).Select(e => e.IsProduction).SingleAsync(TestContext.CancellationToken));

    private static async Task<string> OutcomeAsync(Func<Task> action)
    {
        try
        {
            await action();
            return "done";
        }
        catch (DomainException error)
        {
            return error.Code;
        }
    }

    private async Task<int> RegisterAsync()
    {
        var objectId = Guid.NewGuid();
        var userId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(objectId, [], TestContext.CancellationToken));
        _objectIds[userId] = objectId;
        return userId;
    }

    private Task<int> CreateAsync(Guid key, string instanceName = "stbilling01") =>
        DraftsAsync(_requesterId, s => s.CreateAsync(new(key, _environmentId, BlueprintRegistry.StoragePrivate.Key, instanceName), TestContext.CancellationToken));

    private Task<int> AddVersionAsync(int requestId, Guid key, string instanceName = "stbilling01") =>
        DraftsAsync(_requesterId, async s => await s.AddVersionAsync(new(key, requestId, await VersionOfAsync(requestId)), Inputs(requestId, instanceName), StackSettings.Default, TestContext.CancellationToken));

    private async Task<int> SubmittedAsync(string instanceName = "stbilling01")
    {
        var requestId = await CreateAsync(Guid.NewGuid(), instanceName);
        await AddVersionAsync(requestId, Guid.NewGuid(), instanceName);
        await SucceededPreviewAsync(requestId, instanceName);
        await DraftsAsync(_requesterId, async s => await s.SubmitAsync(new(Guid.NewGuid(), requestId, await VersionOfAsync(requestId)), TestContext.CancellationToken));
        return requestId;
    }

    private async Task DecideAsync(int approverId, int requestId, Guid key, bool approve, string[]? roles = null)
    {
        var detail = await DetailAsync(requestId);
        var command = new DecideRequestCommand(key, requestId, detail.Summary.Version, detail.Versions[^1].BundleHash, approve ? null : "Use Standard_ZRS.");
        if (approve)
        {
            await ApproveVerifiedAsync(approverId, command, roles);
            return;
        }

        await ApprovalsAsync(approverId, s => s.RejectAsync(command, TestContext.CancellationToken), roles);
    }

    // Verified first, as the request page does (DOP-43): the service refuses an approval without it.
    private Task ApproveVerifiedAsync(int approverId, DecideRequestCommand command, string[]? roles = null) =>
        AsUserAsync(approverId, roles ?? [AppRoles.Approver], services =>
        {
            services.GetRequiredService<TestStepUpEvidence>().VerifyFor(command, _time.GetUtcNow());
            return services.GetRequiredService<ChangeRequestApprovals>().ApproveAsync(command, TestContext.CancellationToken);
        });

    private async Task<int> VersionOfAsync(int requestId) => (await DetailAsync(requestId)).Summary.Version;

    private DeploymentInputs Inputs(int requestId, string instanceName = "stbilling01", string sku = "Standard_LRS") =>
        new(
            BlueprintRegistry.StoragePrivate.Key,
            BlueprintRegistry.StoragePrivate.Version,
            "billing",
            _environmentId,
            "dev",
            ResourceGroupScope.Create(Subscription, "rg-billing-dev"),
            requestId,
            new Dictionary<string, string?> { ["accountName"] = instanceName, ["sku"] = sku });

    private async Task SucceededPreviewAsync(int requestId, string instanceName = "stbilling01")
    {
        var detail = await DetailAsync(requestId);
        var version = detail.Versions[^1];
        await AsUserAsync(_requesterId, [AppRoles.Requester], async services =>
        {
            var run = PreviewRun.Queue(
                Guid.NewGuid(), requestId, version.Number, version.BundleHash, _requesterId, PreviewDeployment.Write(Inputs(requestId, instanceName), StackSettings.Default), _time.GetUtcNow());
            run.Start(run.Version, Guid.NewGuid(), _time.GetUtcNow());
            run.Succeed(run.Version, [], _time.GetUtcNow());
            services.GetRequiredService<IPreviewRunRepository>().Add(run);
            await services.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
        });
    }

    private async Task MakeProductionAsync()
    {
        var version = await EnvironmentVersionAsync();
        await AsAsync<ProjectAdministration, bool>(_adminId, [AppRoles.Admin], async s =>
        {
            await s.ChangeEnvironmentAsync(new(Guid.NewGuid(), _environmentId, version, "dev", Subscription, "rg-billing-dev", EnvironmentKind.Dev, IsProduction: true), TestContext.CancellationToken);
            return true;
        });
    }

    // Straight through the repository: no service runs or verifies a request yet.
    private Task ChangeAsync(int requestId, Action<ChangeRequest> change) =>
        AsUserAsync(_requesterId, [AppRoles.Requester], async services =>
        {
            change((await services.GetRequiredService<IChangeRequestRepository>().GetForUpdateAsync(requestId, TestContext.CancellationToken))!);
            await services.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
        });

    private async Task AsUserAsync(int userId, string[] roles, Func<IServiceProvider, Task> operation)
    {
        await using var scope = _services!.CreateAsyncScope();
        SignIn(scope.ServiceProvider, userId, roles);
        await operation(scope.ServiceProvider);
    }

    private Task<int> EnvironmentVersionAsync() =>
        InScopeAsync<PlatformDbContext, int>(db => db.Set<ProjectEnvironment>().Where(e => e.Id == _environmentId).Select(e => e.Version).SingleAsync(TestContext.CancellationToken));

    private Task<ChangeRequestDetailDto> DetailAsync(int requestId) =>
        InScopeAsync<IChangeRequestRepository, ChangeRequestDetailDto>(async r => (await r.GetAsync(requestId, ChangeRequestProjections.Detail, TestContext.CancellationToken))!);

    private Task<int> AuditCountAsync() => InScopeAsync<PlatformDbContext, int>(db => db.Set<AuditEntry>().CountAsync(TestContext.CancellationToken));

    private Task<List<AuditEntry>> LedgerAsync() =>
        InScopeAsync<PlatformDbContext, List<AuditEntry>>(db => db.Set<AuditEntry>().OrderBy(a => a.Id).ToListAsync(TestContext.CancellationToken));

    private Task SqlAsync(string sql) => InScopeAsync<PlatformDbContext>(db => db.Database.ExecuteSqlRawAsync(sql, TestContext.CancellationToken));

    private static async Task<string> CodeAsync(Func<Task> action) => (await Assert.ThrowsExactlyAsync<DomainException>(action)).Code;

    private Task<T> DraftsAsync<T>(int userId, Func<ChangeRequestDrafts, Task<T>> operation, string[]? roles = null) =>
        AsAsync(userId, roles ?? [AppRoles.Requester], operation);

    private Task DraftsAsync(int userId, Func<ChangeRequestDrafts, Task> operation, string[]? roles = null) =>
        AsUserAsync(userId, roles ?? [AppRoles.Requester], services => operation(services.GetRequiredService<ChangeRequestDrafts>()));

    private Task<T> ApprovalsAsync<T>(int userId, Func<ChangeRequestApprovals, Task<T>> operation, string[]? roles = null) =>
        AsAsync(userId, roles ?? [AppRoles.Approver], operation);

    private Task ApprovalsAsync(int userId, Func<ChangeRequestApprovals, Task> operation, string[]? roles = null) =>
        AsUserAsync(userId, roles ?? [AppRoles.Approver], services => operation(services.GetRequiredService<ChangeRequestApprovals>()));

    private async Task<TResult> AsAsync<TService, TResult>(int userId, string[] roles, Func<TService, Task<TResult>> operation)
        where TService : notnull
    {
        await using var scope = _services!.CreateAsyncScope();
        SignIn(scope.ServiceProvider, userId, roles);
        return await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private void SignIn(IServiceProvider services, int userId, string[] roles) =>
        services.GetRequiredService<ScopeUser>().SignIn(userId, roles, _objectIds[userId]);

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

    // Another session's commit at the point a race would put it.
    private sealed class HookedRequests(IChangeRequestRepository inner) : IChangeRequestRepository
    {
        public Func<Task>? AfterOpenCheck { get; init; }

        public Func<Task>? AfterLoadWithVersions { get; init; }

        /// <summary>Runs once, after the first check for an open request on a stack.</summary>
        public Func<Task>? AfterStackCheck { get; set; }

        public void Add(ChangeRequest request) => inner.Add(request);

        public Task<ChangeRequest?> GetForUpdateAsync(int changeRequestId, CancellationToken cancellationToken) => inner.GetForUpdateAsync(changeRequestId, cancellationToken);

        public async Task<ChangeRequest?> GetForUpdateWithVersionsAsync(int changeRequestId, CancellationToken cancellationToken)
        {
            var request = await inner.GetForUpdateWithVersionsAsync(changeRequestId, cancellationToken);
            if (AfterLoadWithVersions is { } other)
            {
                await other();
            }

            return request;
        }

        public Task<ChangeRequest?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) => inner.GetForUpdateByCreationKeyAsync(creationKey, cancellationToken);

        public Task<TResult?> GetAsync<TResult>(int changeRequestId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            inner.GetAsync(changeRequestId, selector, cancellationToken);

        public Task<TResult?> GetVisibleAsync<TResult>(int changeRequestId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            inner.GetVisibleAsync(changeRequestId, scope, selector, cancellationToken);

        public Task<IReadOnlyList<TResult>> ListVisibleAmongAsync<TResult>(IReadOnlyCollection<int> changeRequestIds, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            inner.ListVisibleAmongAsync(changeRequestIds, scope, selector, cancellationToken);

        public Task<IReadOnlyList<TResult>> ListByProjectAsync<TResult>(int projectId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            inner.ListByProjectAsync(projectId, selector, cancellationToken);

        public Task<IReadOnlyList<TResult>> ListRequestedByAsync<TResult>(int requesterUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            inner.ListRequestedByAsync(requesterUserId, scope, selector, cancellationToken);

        public Task<IReadOnlyList<TResult>> ListAwaitingDecisionAsync<TResult>(int approverUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            inner.ListAwaitingDecisionAsync(approverUserId, scope, selector, cancellationToken);

        public Task<IReadOnlyList<TResult>> ListInStatusAsync<TResult>(ChangeRequestStatus status, int? requesterUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            inner.ListInStatusAsync(status, requesterUserId, scope, selector, cancellationToken);

        public Task<IReadOnlyList<TResult>> ListInStatusByLastChangeAsync<TResult>(ChangeRequestStatus status, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            inner.ListInStatusByLastChangeAsync(status, scope, selector, cancellationToken);

        public Task<bool> AnyInEnvironmentAsync(int environmentId, CancellationToken cancellationToken) => inner.AnyInEnvironmentAsync(environmentId, cancellationToken);

        public async Task<bool> AnyOpenInEnvironmentAsync(int environmentId, CancellationToken cancellationToken)
        {
            var any = await inner.AnyOpenInEnvironmentAsync(environmentId, cancellationToken);
            if (AfterOpenCheck is { } other)
            {
                await other();
            }

            return any;
        }

        public async Task<bool> AnyOpenOnStackAsync(int environmentId, string stackKey, CancellationToken cancellationToken)
        {
            var any = await inner.AnyOpenOnStackAsync(environmentId, stackKey, cancellationToken);
            if (AfterStackCheck is { } other)
            {
                AfterStackCheck = null;
                await other();
            }

            return any;
        }

        public Task<bool> AnyRunOnStackAfterAsync(int environmentId, string stackKey, int exceptChangeRequestId, DateTimeOffset afterUtc, CancellationToken cancellationToken) =>
            inner.AnyRunOnStackAfterAsync(environmentId, stackKey, exceptChangeRequestId, afterUtc, cancellationToken);

        public Task<ChangeRequest?> GetForUpdateWithRunsAsync(int changeRequestId, CancellationToken cancellationToken) => inner.GetForUpdateWithRunsAsync(changeRequestId, cancellationToken);
    }

    // Another session's commit right after the command read the environment, once.
    private sealed class HookedEnvironments(IProjectEnvironmentRepository inner) : IProjectEnvironmentRepository
    {
        private Func<Task>? _afterLoad;

        public Func<Task>? AfterLoad { init => _afterLoad = value; }

        public async Task<ProjectEnvironment?> GetForUpdateAsync(int environmentId, CancellationToken cancellationToken)
        {
            var environment = await inner.GetForUpdateAsync(environmentId, cancellationToken);
            if (Interlocked.Exchange(ref _afterLoad, null) is { } other)
            {
                await other();
            }

            return environment;
        }

        public void Add(ProjectEnvironment environment) => inner.Add(environment);

        public void Remove(ProjectEnvironment environment) => inner.Remove(environment);

        public Task<ProjectEnvironment?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) => inner.GetForUpdateByCreationKeyAsync(creationKey, cancellationToken);

        public Task<int> CountInProjectAsync(int projectId, CancellationToken cancellationToken) => inner.CountInProjectAsync(projectId, cancellationToken);

        public Task<IReadOnlyList<TResult>> ListAsync<TResult>(Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken) => inner.ListAsync(selector, cancellationToken);

        public Task<IReadOnlyList<TResult>> ListInProjectsAsync<TResult>(IReadOnlyCollection<int> projectIds, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken) =>
            inner.ListInProjectsAsync(projectIds, selector, cancellationToken);

        public Task<IReadOnlyList<TResult>> ListAmongAsync<TResult>(
            IReadOnlyCollection<int> environmentIds, RequestScope scope, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken) =>
            inner.ListAmongAsync(environmentIds, scope, selector, cancellationToken);

        public Task<TResult?> GetAsync<TResult>(int environmentId, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken) =>
            inner.GetAsync(environmentId, selector, cancellationToken);

        public Task<IReadOnlyList<InventoryGroupKey>> ListVisibleAmongAsync(InventoryScope scope, IReadOnlyCollection<InventoryGroupKey> groups, CancellationToken cancellationToken) =>
            inner.ListVisibleAmongAsync(scope, groups, cancellationToken);

        public Task<IReadOnlyList<SharedGroup>> ListSharedAmongAsync(IReadOnlyCollection<InventoryGroupKey> groups, CancellationToken cancellationToken) => inner.ListSharedAmongAsync(groups, cancellationToken);

        public Task<IReadOnlyList<InventoryGroupKey>> ListGroupsAsync(CancellationToken cancellationToken) => inner.ListGroupsAsync(cancellationToken);

        public Task<bool> AnyVisibleAsync(InventoryScope scope, CancellationToken cancellationToken) => inner.AnyVisibleAsync(scope, cancellationToken);

        public Task<TResult?> GetVisibleAsync<TResult>(int environmentId, InventoryScope scope, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken) =>
            inner.GetVisibleAsync(environmentId, scope, selector, cancellationToken);
    }

    private sealed class NoScans : IInventorySyncTrigger
    {
        public void RequestScan() => throw new NotSupportedException("These tests never scan.");
    }

    // Registration runs with no user, as sign-in does; every other operation as the user signed in here.
    private sealed class ScopeUser : ICurrentUser, IJobActor
    {
        private int? _userId;
        private string[]? _roles;
        private Guid? _objectId;

        public int UserId => _userId ?? throw NoUser();

        public Guid ObjectId => _objectId ?? throw NoUser();

        public IReadOnlyList<string> Roles => _roles ?? throw NoUser();

        public void SignIn(int userId, string[] roles, Guid objectId)
        {
            _userId = userId;
            _roles = roles;
            _objectId = objectId;
        }

        // A job's scope records its write for this person and gets no roles, as the host's OperationUser does.
        public void ActAs(int userId) => _userId = _userId is { } signedIn && signedIn != userId ? throw new InvalidOperationException("This scope already has a user.") : userId;

        private static InvalidOperationException NoUser() => new("No user is signed in to this scope.");
    }
}
