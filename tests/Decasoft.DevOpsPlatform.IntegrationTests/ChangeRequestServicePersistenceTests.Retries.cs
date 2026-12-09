using Decasoft.DevOpsPlatform.Application.Projects;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Verifications;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// Recovering a failed run (DOP-192) over SQL: the attempt Retry stores, the stack and environment it holds again, and its repeats.
public sealed partial class ChangeRequestServicePersistenceTests
{
    private const string MigrationBeforeAttempts = "20261208234326_PlatformSettings";
    private const string AttemptsMigration = "RunAttempts";

    [TestMethod]
    public async Task AfterARetryTheStoredRunsHoldAttemptTwoOfTheVersionNotRunYet()
    {
        var requestId = await FailedRequestAsync();

        await RetryAsync(_requesterId, requestId, Guid.NewGuid());

        var hash = (await DetailAsync(requestId)).Versions.Single().BundleHash;
        Assert.AreEqual($"{requestId}|1|{hash}|1|{_requesterId}|{At}|{TimeSpan.Zero};{requestId}|1|{hash}|2|||", string.Join(';', await RunRowsAsync()));
        Assert.AreEqual($"{ChangeRequestStatus.Approved}|2", await StatusAndAttemptsAsync(requestId));
    }

    [TestMethod]
    public async Task MarkAsRunAfterARetryMarksTheStoredAttemptTwo()
    {
        var requestId = await FailedRequestAsync();
        await RetryAsync(_requesterId, requestId, Guid.NewGuid());

        await MarkRunAsync(_approverId, requestId, Guid.NewGuid(), [AppRoles.Approver]);

        var hash = (await DetailAsync(requestId)).Versions.Single().BundleHash;
        Assert.AreEqual($"{requestId}|1|{hash}|2|{_approverId}|{At}|{TimeSpan.Zero}", (await RunRowsAsync())[1]);
        Assert.AreEqual($"{ChangeRequestStatus.Run}|2", await StatusAndAttemptsAsync(requestId));
    }

    [TestMethod]
    public async Task ARetryIsRefusedWhileAnotherRequestHoldsTheStack()
    {
        var requestId = await FailedRequestAsync();
        await CreateAsync(Guid.NewGuid());

        var refused = await OutcomeAsync(() => RetryAsync(_requesterId, requestId, Guid.NewGuid()));

        Assert.AreEqual(ChangeRequestErrorCodes.StackHasOpenRequest, refused);
        Assert.AreEqual($"{ChangeRequestStatus.Failed}|1", await StatusAndAttemptsAsync(requestId));
    }

    [TestMethod]
    public async Task ARetryIsRefusedWhenAnotherRequestWasMarkedAsRunOnTheStackAfterThisOne()
    {
        var requestId = await FailedRequestAsync();
        _time.Advance(TimeSpan.FromMinutes(5));
        var newer = await ApprovedAsync();
        await MarkRunAsync(_requesterId, newer, Guid.NewGuid());

        var refused = await OutcomeAsync(() => RetryAsync(_requesterId, requestId, Guid.NewGuid()));

        Assert.AreEqual(ChangeRequestErrorCodes.NewerRunOnStack, refused);
        Assert.AreEqual($"{ChangeRequestStatus.Failed}|1", await StatusAndAttemptsAsync(requestId));
    }

    [TestMethod]
    public async Task ARetryIsAcceptedWhenTheOnlyOtherRunOnTheStackCameBeforeIt()
    {
        await FailedRequestAsync();
        _time.Advance(TimeSpan.FromMinutes(5));
        var requestId = await FailedRequestAsync();

        await RetryAsync(_requesterId, requestId, Guid.NewGuid());

        Assert.AreEqual($"{ChangeRequestStatus.Approved}|2", await StatusAndAttemptsAsync(requestId));
    }

    [TestMethod]
    public async Task AnEnvironmentEditThatReadNoOpenRequestBeforeARetryCommittedFailsOnTheEnvironmentsVersion()
    {
        var requestId = await FailedRequestAsync();
        var environmentVersion = await EnvironmentVersionAsync();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => EditEnvironmentRacingAsync(environmentVersion, () => RetryAsync(_requesterId, requestId, Guid.NewGuid())));

        Assert.AreEqual($"{PersistenceErrorCodes.ConcurrencyConflict}|{DomainErrorKind.Conflict}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual($"{ChangeRequestStatus.Approved}|False", $"{(await DetailAsync(requestId)).Summary.Status}|{await IsProductionAsync()}");
    }

    [TestMethod]
    public async Task FixAsNewVersionIsRefusedWhileAnotherRequestHoldsTheStack()
    {
        var requestId = await FailedRequestAsync();
        await CreateAsync(Guid.NewGuid());

        var refused = await OutcomeAsync(() => AddVersionAsync(requestId, Guid.NewGuid()));

        Assert.AreEqual(ChangeRequestErrorCodes.StackHasOpenRequest, refused);
        Assert.AreEqual($"{ChangeRequestStatus.Failed}|1", $"{(await DetailAsync(requestId)).Summary.Status}|{(await DetailAsync(requestId)).Versions.Count}");
    }

    [TestMethod]
    public async Task FixAsNewVersionAnswersTheStackHeldWhenTheIndexRefusesTheReopenedRequest()
    {
        var requestId = await FailedRequestAsync();
        var other = 0;

        var refused = await OutcomeAsync(() => AsUserAsync(_requesterId, [AppRoles.Requester], async services =>
        {
            var racing = new HookedRequests(services.GetRequiredService<IChangeRequestRepository>()) { AfterStackCheck = async () => other = await CreateAsync(Guid.NewGuid()) };
            var drafts = ActivatorUtilities.CreateInstance<ChangeRequestDrafts>(services, (IChangeRequestRepository)racing);
            await drafts.AddVersionAsync(new(Guid.NewGuid(), requestId, await VersionOfAsync(requestId)), Inputs(requestId), StackSettings.Default, TestContext.CancellationToken);
        }));

        Assert.AreEqual(ChangeRequestErrorCodes.StackHasOpenRequest, refused);
        Assert.AreEqual($"{ChangeRequestStatus.Failed}|{ChangeRequestStatus.Draft}", $"{(await DetailAsync(requestId)).Summary.Status}|{(await DetailAsync(other)).Summary.Status}");
    }

    [TestMethod]
    public async Task ARetryAnswersTheStackHeldWhenAnotherRequestTakesItAfterTheCheck()
    {
        var requestId = await FailedRequestAsync();
        var other = 0;

        var refused = await OutcomeAsync(() => AsUserAsync(_requesterId, [AppRoles.Requester], async services =>
        {
            var racing = new HookedRequests(services.GetRequiredService<IChangeRequestRepository>()) { AfterStackCheck = async () => other = await CreateAsync(Guid.NewGuid()) };
            var retries = ActivatorUtilities.CreateInstance<RequestRetries>(services, (IChangeRequestRepository)racing);
            var runs = ActivatorUtilities.CreateInstance<ChangeRequestRuns>(services, retries);
            await runs.RetryAsync(new(Guid.NewGuid(), requestId, await VersionOfAsync(requestId)), TestContext.CancellationToken);
        }));

        Assert.AreEqual(ChangeRequestErrorCodes.StackHasOpenRequest, refused);
        Assert.AreEqual($"{ChangeRequestStatus.Failed}|1|{ChangeRequestStatus.Draft}", $"{await StatusAndAttemptsAsync(requestId)}|{(await DetailAsync(other)).Summary.Status}");
    }

    [TestMethod]
    public async Task AnEnvironmentEditThatReadNoOpenRequestBeforeAFixCommittedFailsOnTheEnvironmentsVersion()
    {
        var requestId = await FailedRequestAsync();
        var environmentVersion = await EnvironmentVersionAsync();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => EditEnvironmentRacingAsync(environmentVersion, () => AddVersionAsync(requestId, Guid.NewGuid())));

        Assert.AreEqual($"{PersistenceErrorCodes.ConcurrencyConflict}|{DomainErrorKind.Conflict}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual($"{ChangeRequestStatus.Draft}|False", $"{(await DetailAsync(requestId)).Summary.Status}|{await IsProductionAsync()}");
    }

    [TestMethod]
    public async Task ARetryWhoseCommitAnswerWasLostLeavesOneStatusChangeOneAttemptAndOneAuditEntry()
    {
        var requestId = await FailedRequestAsync();
        var before = (await DetailAsync(requestId)).Summary.Version;
        var key = Guid.NewGuid();

        _commits.LoseNextAnswer();
        await RetryAsync(_requesterId, requestId, key);

        var history = await InScopeAsync<PlatformDbContext, int>(db => db.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM [ChangeRequestsHistory] WHERE [Id] = {requestId} AND [Status] = N'Failed' AND [Version] = {before}")
            .SingleAsync(TestContext.CancellationToken));
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"{ChangeRequestStatus.Approved}|{before + 1}", $"{(await DetailAsync(requestId)).Summary.Status}|{(await DetailAsync(requestId)).Summary.Version}");
        Assert.AreEqual(1, history, "The failed row was replaced once.");
        Assert.AreEqual(1, (await LedgerAsync()).Count(e => e.CreationKey == key && e.Action == AuditEntry.ChangeRequestRetried));
        Assert.HasCount(2, await RunRowsAsync());
    }

    [TestMethod]
    public async Task AFixWhoseCommitAnswerWasLostLeavesOneNewVersion()
    {
        var requestId = await FailedRequestAsync();
        var key = Guid.NewGuid();

        _commits.LoseNextAnswer();
        var number = await AddVersionAsync(requestId, key);

        var detail = await DetailAsync(requestId);
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"2|{ChangeRequestStatus.Draft}|2", $"{number}|{detail.Summary.Status}|{detail.Versions.Count}");
        Assert.AreEqual(1, (await LedgerAsync()).Count(e => e.CreationKey == key && e.Action == AuditEntry.ChangeRequestVersionAdded));
    }

    [TestMethod]
    public async Task TheFailedRequestsToRecoverAreReadFromSql()
    {
        var failed = await FailedRequestAsync();
        await ApprovedAsync("stbilling02");

        var approver = await AsAsync<ChangeRequestRuns, FailedRequestListDto>(_approverId, [AppRoles.Approver], s => s.ListToRecoverAsync(TestContext.CancellationToken));

        Assert.AreEqual($"{failed}", string.Join(',', approver.Requests.Select(r => r.ChangeRequestId)));
    }

    [TestMethod]
    public async Task TheDatabaseRefusesARunMarkedByAPersonWithoutATime()
    {
        var requestId = await FailedRequestAsync();
        var hash = (await DetailAsync(requestId)).Versions.Single().BundleHash;

        var half = await Assert.ThrowsExactlyAsync<Microsoft.Data.SqlClient.SqlException>(() => SqlAsync(
            "INSERT INTO [ChangeRequestRuns] ([ChangeRequestId], [CreationKey], [VersionNumber], [BundleHash], [Attempt], [MarkedByUserId]) "
            + $"VALUES ({requestId}, '{Guid.NewGuid()}', 1, '{hash}', 2, {_approverId})"));

        Assert.Contains("CK_ChangeRequestRuns_Marked", half.Message);
    }

    // A generated script compiles each migration as one batch, and sqlcmd runs it with QUOTED_IDENTIFIER off (DOP-150).
    [TestMethod]
    public async Task TheAttemptsMigrationAppliesAsASqlScriptWithQuotedIdentifierOffOverARunAlreadyStored()
    {
        var requestId = await ApprovedAsync();
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(MigrationBeforeAttempts, TestContext.CancellationToken));
        var hash = (await DetailAsync(requestId)).Versions.Single().BundleHash;
        await SqlAsync(
            "INSERT INTO [ChangeRequestRuns] ([ChangeRequestId], [CreationKey], [VersionNumber], [BundleHash], [Attempt], [MarkedByUserId], [MarkedAtUtc]) "
            + $"VALUES ({requestId}, '{Guid.NewGuid()}', 1, '{hash}', 1, {_requesterId}, SYSUTCDATETIME())");
        var script = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(db.GetService<IMigrator>().GenerateScript(MigrationBeforeAttempts, AttemptsMigration)));

        await InScopeAsync<PlatformDbContext>(db => MigrationScript.RunAsSqlcmdAsync(db.Database.GetConnectionString()!, script, TestContext.CancellationToken));

        Assert.IsTrue(
            (await InScopeAsync<PlatformDbContext, IEnumerable<string>>(db => db.Database.GetAppliedMigrationsAsync(TestContext.CancellationToken))).Last().EndsWith($"_{AttemptsMigration}", StringComparison.Ordinal));
        // The rows are read through today's model, which a later migration (PlatformRuns, DOP-170) shaped.
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(TestContext.CancellationToken));
        Assert.AreEqual($"{requestId}|1|{hash}|1|{_requesterId}", string.Join('|', Assert.ContainsSingle(await RunRowsAsync()).Split('|').Take(5)));
    }

    private async Task<int> FailedRequestAsync()
    {
        var requestId = await RunRequestAsync();
        var claimed = await ClaimAsync();
        await InScopeAsync<VerificationResults>(results => results.RecordAsync(
            claimed.RunVerificationId, claimed.Version, new VerificationReading([new(Storage, PreviewChangeKind.Delete, [])], Succeeded), TestContext.CancellationToken));
        Assert.AreEqual(ChangeRequestStatus.Failed, (await DetailAsync(requestId)).Summary.Status, "Arranged: the verification found a difference.");
        return requestId;
    }

    private Task RetryAsync(int userId, int requestId, Guid key, string[]? roles = null) =>
        AsUserAsync(userId, roles ?? [AppRoles.Requester], async services =>
            await services.GetRequiredService<ChangeRequestRuns>().RetryAsync(new(key, requestId, await VersionOfAsync(requestId)), TestContext.CancellationToken));

    private Task<string> StatusAndAttemptsAsync(int requestId) =>
        InScopeAsync<PlatformDbContext, string>(db => db.Set<ChangeRequest>()
            .Where(r => r.Id == requestId).Select(r => $"{r.Status}|{r.LatestVersionRuns}").SingleAsync(TestContext.CancellationToken));

    // The edit reads "no open request" on the failed request; the reopening commits before the edit saves.
    private async Task EditEnvironmentRacingAsync(int environmentVersion, Func<Task> reopen)
    {
        await using var scope = _services!.CreateAsyncScope();
        SignIn(scope.ServiceProvider, _adminId, [AppRoles.Admin]);
        var racing = new HookedRequests(scope.ServiceProvider.GetRequiredService<IChangeRequestRepository>()) { AfterOpenCheck = reopen };
        var administration = ActivatorUtilities.CreateInstance<ProjectAdministration>(scope.ServiceProvider, (IChangeRequestRepository)racing);
        await administration.ChangeEnvironmentAsync(
            new(Guid.NewGuid(), _environmentId, environmentVersion, "dev", Subscription, "rg-billing-dev", EnvironmentKind.Dev, IsProduction: true), TestContext.CancellationToken);
    }
}
