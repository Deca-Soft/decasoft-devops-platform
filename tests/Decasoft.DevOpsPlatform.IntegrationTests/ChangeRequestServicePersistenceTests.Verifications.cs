using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Verifications;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Verifications;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// Verification after a run (DOP-191) over SQL: what a result stores and reads back, who it names, its lost commit, and its migration.
public sealed partial class ChangeRequestServicePersistenceTests
{
    private const string MigrationBeforeVerifications = "20261208195538_AgentTurnLeases";
    private const string VerificationsMigration = "RunVerifications";
    private const string Storage = "/subscriptions/55555555-5555-5555-5555-555555555555/resourceGroups/rg-billing-dev/providers/Microsoft.Storage/storageAccounts/stbilling01";

    private static readonly StackReading Succeeded = new("succeeded", []);

    private static VerificationReading NoDifference => new([new(Storage, PreviewChangeKind.NoChange, [])], Succeeded);

    private readonly CountingWakes _wakes = new();

    [TestMethod]
    public async Task MarkAsRunStoresAQueuedVerificationOfThatRunAndWakesTheJob()
    {
        var requestId = await ApprovedAsync();

        await MarkRunAsync(_requesterId, requestId, Guid.NewGuid());

        Assert.AreEqual($"{requestId}|1|1|{_requesterId}|{VerificationStatus.Queued}", Assert.ContainsSingle(await VerificationRowsAsync()));
        Assert.AreEqual(1, _wakes.Count);
    }

    [TestMethod]
    public async Task TheDifferencesOfAFailedVerificationAreStoredAndReadBackWithNoPropertyValue()
    {
        var requestId = await RunRequestAsync();
        var claimed = await ClaimAsync();

        await InScopeAsync<VerificationResults>(results => results.RecordAsync(claimed.RunVerificationId, claimed.Version, new VerificationReading(
            [
                new ComparedChange(Storage, PreviewChangeKind.Modify, [new("properties.minimumTlsVersion", PropertyChangeKind.Modify), new("tags.owner", PropertyChangeKind.NoEffect)]),
                new ComparedChange(Storage + "-logs", PreviewChangeKind.Create, []),
                new ComparedChange("/subscriptions/55555555-5555-5555-5555-555555555555/resourceGroups/rg-billing-dev/providers/Microsoft.KeyVault/vaults/kv-other", PreviewChangeKind.Ignore, []),
            ],
            new StackReading("succeeded", [new(Storage, StackResourceState.Applied, null), new(Storage + "-logs", StackResourceState.Applied, null)])), TestContext.CancellationToken));
        var shown = (await PageAsync(requestId)).LatestVerification!;

        Assert.AreEqual($"{ChangeRequestStatus.Failed}|{VerificationStatus.Differences}|2|1", $"{(await DetailAsync(requestId)).Summary.Status}|{shown.Status}|{shown.DifferenceCount}|{shown.NotComparedCount}");
        Assert.AreEqual(
            $"{Storage} Modify properties.minimumTlsVersion Modify;{Storage}-logs Create  ",
            string.Join(';', shown.Changes.Select(c => $"{c.ResourceId} {c.Kind} {c.PropertyPath} {c.PropertyChange}")));
        Assert.AreEqual(
            $"True|succeeded|{Storage} Applied ;{Storage}-logs Applied |{TemplateHashChecks.NotChecked}",
            $"{shown.StackFound}|{shown.StackProvisioningState}|{string.Join(';', shown.StackResources.Select(r => $"{r.ResourceId} {r.State} {r.ErrorCode}"))}|{shown.TemplateHashCheck}");
        Assert.AreEqual(
            "Id,Kind,PropertyChange,PropertyPath,ResourceId,RunVerificationId",
            await ScalarStringAsync("SELECT STRING_AGG([COLUMN_NAME], ',') WITHIN GROUP (ORDER BY [COLUMN_NAME]) AS [Value] FROM INFORMATION_SCHEMA.COLUMNS WHERE [TABLE_NAME] = 'RunVerificationChanges'"),
            "A change row has a path and a change type, and no column for a property's value.");
    }

    [TestMethod]
    public async Task AfterAVerificationThePreviewPanelAndTheLatestPreviewStillReturnTheVersionsPreview()
    {
        var requestId = await RunRequestAsync();
        var previewBefore = (await PageAsync(requestId)).LatestPreview!;
        var previewRunsBefore = await PreviewRunCountAsync();
        var claimed = await ClaimAsync();

        await InScopeAsync<VerificationResults>(results => results.RecordAsync(claimed.RunVerificationId, claimed.Version, NoDifference, TestContext.CancellationToken));

        var page = await PageAsync(requestId);
        var latest = await InScopeAsync<IPreviewRunRepository, int>(async previews =>
            (await previews.GetLatestForVersionAsync(requestId, 1, r => new { r.Id }, TestContext.CancellationToken))!.Id);
        Assert.AreEqual($"{previewBefore.PreviewRunId}|{previewBefore.PreviewRunId}|{previewRunsBefore}", $"{page.LatestPreview!.PreviewRunId}|{latest}|{await PreviewRunCountAsync()}");
        Assert.AreEqual(VerificationStatus.Verified, page.LatestVerification!.Status);
    }

    [TestMethod]
    public async Task TheJobRecordsVerifiedInAScopeWithNoSignedInUserForThePersonWhoStartedIt()
    {
        var requestId = await RunRequestAsync();
        var claimed = await ClaimAsync();
        var auditBefore = await AuditCountAsync();

        await InScopeAsync<VerificationResults>(results => results.RecordAsync(claimed.RunVerificationId, claimed.Version, NoDifference, TestContext.CancellationToken));

        var entry = (await LedgerAsync()).Skip(auditBefore).Single();
        var modifiedBy = await InScopeAsync<PlatformDbContext, int?>(db => db.Set<ChangeRequest>().Where(r => r.Id == requestId).Select(r => r.ModifiedByUserId).SingleAsync(TestContext.CancellationToken));
        Assert.AreEqual($"{AuditEntry.ChangeRequestVerified}|{_requesterId}|{requestId}", $"{entry.Action}|{entry.ActorUserId}|{entry.ChangeRequestId}");
        Assert.AreEqual($"{ChangeRequestStatus.Verified}|{_requesterId}", $"{(await DetailAsync(requestId)).Summary.Status}|{modifiedBy}");
    }

    [TestMethod]
    public async Task RecordingAVerificationsResultWhoseCommitAnswerWasLostLeavesOneStatusChangeAndOneAuditEntry()
    {
        var requestId = await RunRequestAsync();
        var claimed = await ClaimAsync();
        var before = (await DetailAsync(requestId)).Summary.Version;
        var auditBefore = await AuditCountAsync();

        _commits.LoseNextAnswer();
        await InScopeAsync<VerificationResults>(results => results.RecordAsync(claimed.RunVerificationId, claimed.Version, NoDifference, TestContext.CancellationToken));

        var after = (await DetailAsync(requestId)).Summary;
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"{ChangeRequestStatus.Verified}|{before + 1}", $"{after.Status}|{after.Version}");
        Assert.AreEqual(AuditEntry.ChangeRequestVerified, (await LedgerAsync()).Skip(auditBefore).Single().Action);
    }

    [TestMethod]
    public async Task VerifyAgainOnAFailedRequestQueuesOneAndASecondPressWhileItWaitsQueuesNothing()
    {
        var requestId = await RunRequestAsync();
        var claimed = await ClaimAsync();
        await InScopeAsync<VerificationResults>(results => results.RecordAsync(
            claimed.RunVerificationId, claimed.Version, new VerificationReading([new(Storage, PreviewChangeKind.Delete, [])], Succeeded), TestContext.CancellationToken));

        await VerifyAgainAsync(_approverId, requestId, [AppRoles.Approver]);
        await VerifyAgainAsync(_requesterId, requestId, [AppRoles.Requester]);

        Assert.AreEqual(
            $"{requestId}|1|1|{_requesterId}|{VerificationStatus.Differences};{requestId}|1|1|{_approverId}|{VerificationStatus.Queued}",
            string.Join(';', await VerificationRowsAsync()));
        Assert.AreEqual(ChangeRequestStatus.Failed, (await DetailAsync(requestId)).Summary.Status);
    }

    [TestMethod]
    public async Task TheDatabaseRefusesASecondOpenVerificationForARequest()
    {
        var requestId = await RunRequestAsync();
        var hash = (await DetailAsync(requestId)).Versions.Single().BundleHash;

        var twice = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync(
            "INSERT INTO [RunVerifications] ([CreationKey], [ChangeRequestId], [VersionNumber], [Attempt], [BundleHash], [RequestedByUserId], [Status], [QueuedAtUtc], "
            + "[ExpiresAtUtc], [DifferenceCount], [NotComparableCount], [NoDifferenceCount], [NotComparedCount], [ChangesOmitted], [AppliedCount], [FailedCount], "
            + "[StackResourcesOmitted], [Version]) "
            + $"VALUES (NEWID(), {requestId}, 1, 1, '{hash}', {_requesterId}, N'Running', SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), 0, 0, 0, 0, 0, 0, 0, 0, 1)"));

        Assert.Contains(RunVerificationConfigurationIndex, twice.Message);
    }

    // A generated script compiles each migration as one batch, and sqlcmd runs it with QUOTED_IDENTIFIER off (DOP-150).
    [TestMethod]
    public async Task TheVerificationsMigrationAppliesAsASqlScriptWithQuotedIdentifierOff()
    {
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(MigrationBeforeVerifications, TestContext.CancellationToken));
        var script = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(db.GetService<IMigrator>().GenerateScript(MigrationBeforeVerifications, VerificationsMigration)));

        await InScopeAsync<PlatformDbContext>(db => MigrationScript.RunAsSqlcmdAsync(db.Database.GetConnectionString()!, script, TestContext.CancellationToken));
        var applied = (await InScopeAsync<PlatformDbContext, IEnumerable<string>>(db => db.Database.GetAppliedMigrationsAsync(TestContext.CancellationToken))).Last();

        // The model writes every ledger column and Mark as run writes to PlatformRuns (DOP-170), so the later migrations come first; the table the script made stays.
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(TestContext.CancellationToken));
        var requestId = await ApprovedAsync();
        await MarkRunAsync(_requesterId, requestId, Guid.NewGuid());

        Assert.IsTrue(applied.EndsWith($"_{VerificationsMigration}", StringComparison.Ordinal));
        Assert.ContainsSingle(await VerificationRowsAsync());
    }

    private const string RunVerificationConfigurationIndex = "UX_RunVerifications_OpenPerRequest";

    private async Task<int> RunRequestAsync()
    {
        var requestId = await ApprovedAsync();
        await MarkRunAsync(_requesterId, requestId, Guid.NewGuid());
        return requestId;
    }

    private async Task<ClaimedVerification> ClaimAsync()
    {
        var claimed = await InScopeAsync<VerificationRuns, ClaimedVerification?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken));
        Assert.IsNotNull(claimed?.Deployment, "Arranged: the job took the verification with the version's stored deployment.");
        return claimed;
    }

    private Task VerifyAgainAsync(int userId, int requestId, string[] roles) =>
        AsUserAsync(userId, roles, async services =>
            await services.GetRequiredService<ChangeRequestRuns>().VerifyAgainAsync(new(Guid.NewGuid(), requestId, await VersionOfAsync(requestId)), TestContext.CancellationToken));

    private async Task<ChangeRequestPageDto> PageAsync(int requestId)
    {
        ChangeRequestPageDto? page = null;
        await AsUserAsync(_requesterId, [AppRoles.Requester], async services =>
            page = await services.GetRequiredService<ChangeRequestViews>().GetPageAsync(requestId, TestContext.CancellationToken));
        return page!;
    }

    private Task<List<string>> VerificationRowsAsync() =>
        InScopeAsync<PlatformDbContext, List<string>>(async db => [.. (await db.Set<RunVerification>().OrderBy(v => v.Id).ToListAsync(TestContext.CancellationToken))
            .Select(v => $"{v.ChangeRequestId}|{v.VersionNumber}|{v.Attempt}|{v.RequestedByUserId}|{v.Status}")]);

    private Task<int> PreviewRunCountAsync() => InScopeAsync<PlatformDbContext, int>(db => db.Set<PreviewRun>().CountAsync(TestContext.CancellationToken));

    private Task<string> ScalarStringAsync(string sql) =>
        InScopeAsync<PlatformDbContext, string>(db => db.Database.SqlQueryRaw<string>(sql).SingleAsync(TestContext.CancellationToken));

    private sealed class CountingWakes : IPreviewQueueTrigger
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void RequestRun() => Interlocked.Increment(ref _count);
    }

    // These tests record results themselves; a call to Azure here would be a defect.
    private sealed class RefusedVerificationReader : IRunVerificationReader
    {
        public Task<StackReading?> ReadStackAsync(ResourceGroupScope scope, StackName stackName, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The SQL tests never reach Azure.");

        public Task<IReadOnlyList<ComparedChange>> CompareAsync(PreparedDeployment deployment, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The SQL tests never reach Azure.");
    }
}
