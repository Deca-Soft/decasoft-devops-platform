using Decasoft.DevOpsPlatform.Application.Azure.Verifications;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Verifications;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// The Execution page's reads and the run history (DOP-193) over SQL: each group capped on its own, in one exact order, the time
// of the last status change every move stamps, and the index's migration.
public sealed partial class ChangeRequestServicePersistenceTests
{
    private const string LastChangeMigration = "RequestsByLastChange";

    [TestMethod]
    public async Task AnExecutionGroupWithMoreRequestsThanItsCapReturnsTheCapAndSaysThereAreMore()
    {
        await SeedApprovedAsync(ChangeRequest.ListMaxCount + 1);

        var listed = await ExecutionAsync();

        var ready = listed.Groups.Single(g => g.Status == ChangeRequestStatus.Approved);
        Assert.AreEqual($"{ChangeRequest.ListMaxCount}|True", $"{ready.Requests.Count}|{ready.MoreThanListed}");
        Assert.IsTrue(ready.Requests.All(r => r.Request.Status == ChangeRequestStatus.Approved));
        Assert.IsTrue(listed.Groups.Where(g => g.Status != ChangeRequestStatus.Approved).All(g => g.Requests.Count == 0 && !g.MoreThanListed));
    }

    [TestMethod]
    public async Task TwoReadsOfAGroupReturnTheSameRequestsInTheSameOrderTheLatestChangedFirstThenTheHigherId()
    {
        var older = await SeedAsync(3, "stolder", verified: false);
        _time.Advance(TimeSpan.FromMinutes(1));
        var newer = await SeedAsync(3, "stnewer", verified: false);

        var first = await ExecutionAsync();
        var second = await ExecutionAsync();

        int[] Ready(ExecutionListDto list) => [.. list.Groups.Single(g => g.Status == ChangeRequestStatus.Approved).Requests.Select(r => r.Request.ChangeRequestId)];
        CollectionAssert.AreEqual(Ready(first), Ready(second));
        CollectionAssert.AreEqual(newer.AsEnumerable().Reverse().Concat(older.AsEnumerable().Reverse()).ToArray(), Ready(first));
        Assert.AreEqual(
            $"{At.AddMinutes(1)}|{At}",
            $"{first.Groups[0].Requests[0].ChangedAtUtc}|{first.Groups[0].Requests[^1].ChangedAtUtc}",
            "Each item carries the time its row last changed.");
    }

    [TestMethod]
    public async Task AFullVerifiedGroupDoesNotChangeWhatReadyToRunReturns()
    {
        var ready = await SeedAsync(2, "stready", verified: false);
        var before = (await ExecutionAsync()).Groups.Single(g => g.Status == ChangeRequestStatus.Approved);
        _time.Advance(TimeSpan.FromMinutes(1));

        await SeedAsync(ChangeRequest.ListMaxCount + 1, "stdone", verified: true);

        var after = await ExecutionAsync();
        var readyAfter = after.Groups.Single(g => g.Status == ChangeRequestStatus.Approved);
        var verified = after.Groups.Single(g => g.Status == ChangeRequestStatus.Verified);
        CollectionAssert.AreEqual(ready.AsEnumerable().Reverse().ToArray(), readyAfter.Requests.Select(r => r.Request.ChangeRequestId).ToArray());
        CollectionAssert.AreEqual(before.Requests.Select(r => r.Request.ChangeRequestId).ToArray(), readyAfter.Requests.Select(r => r.Request.ChangeRequestId).ToArray());
        Assert.IsFalse(readyAfter.MoreThanListed);
        Assert.AreEqual($"{ChangeRequest.ListMaxCount}|True", $"{verified.Requests.Count}|{verified.MoreThanListed}");
    }

    [TestMethod]
    public async Task EveryStatusMoveStampsTheTimeTheRequestLastChanged()
    {
        var seen = new List<string>();
        var requestId = 0;
        async Task Step(string name, Func<Task> move)
        {
            _time.Advance(TimeSpan.FromSeconds(10));
            await move();
            seen.Add($"{name}:{await StatusOfAsync(requestId)}:{await ChangedAtAsync(requestId) == _time.GetUtcNow()}");
        }

        requestId = await CreateAsync(Guid.NewGuid());
        await AddVersionAsync(requestId, Guid.NewGuid());
        await SucceededPreviewAsync(requestId);
        await Step("submit", () => DraftsAsync(_requesterId, async s => await s.SubmitAsync(new(Guid.NewGuid(), requestId, await VersionOfAsync(requestId)), TestContext.CancellationToken)));
        await Step("approve", () => DecideAsync(_approverId, requestId, Guid.NewGuid(), approve: true));
        await Step("run", () => MarkRunAsync(_requesterId, requestId, Guid.NewGuid()));
        await Step("fail", () => RecordAsync(new VerificationReading([new(Storage, PreviewChangeKind.Delete, [])], Succeeded)));
        await Step("retry", () => RetryAsync(_requesterId, requestId, Guid.NewGuid()));
        await Step("run again", () => MarkRunAsync(_requesterId, requestId, Guid.NewGuid()));
        await Step("verify", () => RecordAsync(NoDifference));
        var cancelled = requestId = await ApprovedAsync("stbilling02");
        await Step("cancel", () => DraftsAsync(_requesterId, async s => await s.CancelAsync(new(Guid.NewGuid(), cancelled, await VersionOfAsync(cancelled)), TestContext.CancellationToken)));

        Assert.AreEqual(
            "submit:Submitted:True;approve:Approved:True;run:Run:True;fail:Failed:True;retry:Approved:True;run again:Run:True;verify:Verified:True;cancel:Cancelled:True",
            string.Join(';', seen));
    }

    [TestMethod]
    public async Task TheRequestPageReadsEveryAttemptFromSqlWithTheNewestCheckOfEach()
    {
        var requestId = await FailedRequestAsync();
        await VerifyAgainAsync(_requesterId, requestId, [AppRoles.Requester]);
        await RecordAsync(new VerificationReading([], Succeeded));
        Assert.AreEqual(
            $"{VerificationStatus.Differences},{VerificationStatus.CouldNotVerify}",
            string.Join(',', (await VerificationRowsAsync()).Select(row => row.Split('|')[^1])),
            "Arranged: two checks of attempt 1, the newer one concluding nothing.");
        await RetryAsync(_approverId, requestId, Guid.NewGuid(), [AppRoles.Approver]);

        var history = (await PageAsync(requestId)).RunHistory!;

        Assert.AreEqual(
            $"1|2|||;1|1|{At}|{RequestActor.You}|{VerificationStatus.CouldNotVerify}",
            string.Join(';', history.Runs.Select(r => $"{r.VersionNumber}|{r.Attempt}|{r.MarkedAtUtc}|{r.MarkedBy}|{r.Verification}")));
        Assert.IsFalse(history.MoreThanListed);
    }

    // A generated script compiles each migration as one batch, and sqlcmd runs it with QUOTED_IDENTIFIER off (DOP-150).
    [TestMethod]
    public async Task TheLastChangeIndexMigrationAppliesAsASqlScriptWithQuotedIdentifierOffOverRequestsAlreadyStored()
    {
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(MigrationBeforeLastChange, TestContext.CancellationToken));
        var requestId = await ApprovedAsync();
        var script = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(db.GetService<IMigrator>().GenerateScript(MigrationBeforeLastChange, LastChangeMigration)));

        await InScopeAsync<PlatformDbContext>(db => MigrationScript.RunAsSqlcmdAsync(db.Database.GetConnectionString()!, script, TestContext.CancellationToken));

        Assert.IsTrue(
            (await InScopeAsync<PlatformDbContext, IEnumerable<string>>(db => db.Database.GetAppliedMigrationsAsync(TestContext.CancellationToken))).Last().EndsWith($"_{LastChangeMigration}", StringComparison.Ordinal));
        Assert.AreEqual(
            1,
            await InScopeAsync<PlatformDbContext, int>(db => db.Database
                .SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM sys.indexes WHERE [name] = N'IX_ChangeRequests_Status_ModifiedAtUtc_Id'").SingleAsync(TestContext.CancellationToken)));
        Assert.AreEqual(requestId, Assert.ContainsSingle((await ExecutionAsync()).Groups.Single(g => g.Status == ChangeRequestStatus.Approved).Requests).Request.ChangeRequestId);
    }

    private const string MigrationBeforeLastChange = "20261209011625_RunAttempts";

    private Task<ExecutionListDto> ExecutionAsync() =>
        AsAsync<ChangeRequestRuns, ExecutionListDto>(_approverId, [AppRoles.Approver], s => s.ListExecutionAsync(TestContext.CancellationToken));

    private async Task RecordAsync(VerificationReading reading)
    {
        var claimed = await ClaimAsync();
        await InScopeAsync<VerificationResults>(results => results.RecordAsync(claimed.RunVerificationId, claimed.Version, reading, TestContext.CancellationToken));
    }

    private Task<ChangeRequestStatus> StatusOfAsync(int requestId) =>
        InScopeAsync<PlatformDbContext, ChangeRequestStatus>(db => db.Set<ChangeRequest>().Where(r => r.Id == requestId).Select(r => r.Status).SingleAsync(TestContext.CancellationToken));

    private Task<DateTimeOffset?> ChangedAtAsync(int requestId) =>
        InScopeAsync<PlatformDbContext, DateTimeOffset?>(db => db.Set<ChangeRequest>().Where(r => r.Id == requestId).Select(r => r.ModifiedAtUtc).SingleAsync(TestContext.CancellationToken));
}
