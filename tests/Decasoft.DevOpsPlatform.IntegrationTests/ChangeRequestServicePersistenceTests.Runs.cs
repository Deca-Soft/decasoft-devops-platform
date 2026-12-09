using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// Mark as run (DOP-190) over SQL with the real unit of work: the run it stores, what it frees, and its repeats.
public sealed partial class ChangeRequestServicePersistenceTests
{
    private const string MigrationBeforeRuns = "20261208153134_AgentConversations";
    private const string RunsMigration = "MarkAsRun";

    [TestMethod]
    public async Task MarkAsRunStoresARunOfTheApprovedVersionWithAttemptOneThePersonAndTheTime()
    {
        var requestId = await ApprovedAsync();
        var hash = (await DetailAsync(requestId)).Versions.Single().BundleHash;

        await MarkRunAsync(_requesterId, requestId, Guid.NewGuid());

        Assert.AreEqual($"{requestId}|1|{hash}|1|{_requesterId}|{At}|{TimeSpan.Zero}", Assert.ContainsSingle(await RunRowsAsync()));
        Assert.AreEqual($"{ChangeRequestStatus.Run}|1", await InScopeAsync<PlatformDbContext, string>(db => db.Set<ChangeRequest>()
            .Where(r => r.Id == requestId).Select(r => $"{r.Status}|{r.LatestVersionRuns}").SingleAsync(TestContext.CancellationToken)));
    }

    [TestMethod]
    public async Task TheDatabaseRefusesASecondRunWithTheSameRequestVersionAndAttempt()
    {
        var requestId = await ApprovedAsync();
        await MarkRunAsync(_requesterId, requestId, Guid.NewGuid());
        var hash = (await DetailAsync(requestId)).Versions.Single().BundleHash;

        var twice = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync(
            "INSERT INTO [ChangeRequestRuns] ([ChangeRequestId], [CreationKey], [VersionNumber], [BundleHash], [Attempt], [MarkedByUserId], [MarkedAtUtc]) "
            + $"VALUES ({requestId}, '{Guid.NewGuid()}', 1, '{hash}', 1, {_approverId}, SYSUTCDATETIME())"));

        Assert.AreEqual(DuplicateKeyInUniqueIndex, twice.Number);
        Assert.Contains("UX_ChangeRequestRuns_ChangeRequestId_VersionNumber_Attempt", twice.Message);
        Assert.HasCount(1, await RunRowsAsync());
    }

    [TestMethod]
    public async Task AfterMarkAsRunANewRequestForTheSameStackIsAccepted()
    {
        var requestId = await ApprovedAsync();
        await MarkRunAsync(_requesterId, requestId, Guid.NewGuid());

        var next = await CreateAsync(Guid.NewGuid());

        Assert.AreEqual($"{ChangeRequestStatus.Run}|{ChangeRequestStatus.Draft}", $"{(await DetailAsync(requestId)).Summary.Status}|{(await DetailAsync(next)).Summary.Status}");
    }

    [TestMethod]
    public async Task AfterMarkAsRunTheEnvironmentsProductionFlagCanBeChanged()
    {
        var requestId = await ApprovedAsync();
        await MarkRunAsync(_requesterId, requestId, Guid.NewGuid());

        await MakeProductionAsync();

        Assert.IsTrue(await IsProductionAsync());
    }

    [TestMethod]
    public async Task AProductionRequestApprovedByTwoApproversIsMarkedAsRunByAnApprover()
    {
        await MakeProductionAsync();
        var requestId = await SubmittedAsync();
        await DecideAsync(_approverId, requestId, Guid.NewGuid(), approve: true);
        await DecideAsync(_secondApproverId, requestId, Guid.NewGuid(), approve: true, roles: [AppRoles.BackupApprover]);

        await MarkRunAsync(_adminId, requestId, Guid.NewGuid(), [AppRoles.Admin]);

        Assert.AreEqual(ChangeRequestStatus.Run, (await DetailAsync(requestId)).Summary.Status);
        StringAssert.Contains(Assert.ContainsSingle(await RunRowsAsync()), $"|{_adminId}|");
    }

    [TestMethod]
    public async Task AMarkAsRunWhoseCommitAnswerWasLostLeavesOneStatusChangeOneAuditEntryAndOneRun()
    {
        var requestId = await ApprovedAsync();
        var before = (await DetailAsync(requestId)).Summary.Version;
        var key = Guid.NewGuid();

        _commits.LoseNextAnswer();
        await MarkRunAsync(_requesterId, requestId, key);

        var after = await DetailAsync(requestId);
        var history = await InScopeAsync<PlatformDbContext, int>(db => db.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM [ChangeRequestsHistory] WHERE [Id] = {requestId} AND [Status] = N'Approved' AND [Version] = {before}")
            .SingleAsync(TestContext.CancellationToken));
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"{ChangeRequestStatus.Run}|{before + 1}", $"{after.Summary.Status}|{after.Summary.Version}", "The status changed once.");
        Assert.AreEqual(1, history, "The approved row was replaced once.");
        Assert.AreEqual(1, (await LedgerAsync()).Count(e => e.CreationKey == key && e.Action == AuditEntry.ChangeRequestMarkedRun));
        Assert.HasCount(1, await RunRowsAsync());
    }

    [TestMethod]
    public async Task AMarkAsRunWhoseKeyAnotherCommandUsedIsRefusedAndChangesNothing()
    {
        var requestId = await ApprovedAsync();
        var approvalKey = (await LedgerAsync()).Single(e => e.Action == AuditEntry.ChangeRequestApproved && e.ChangeRequestId == requestId).CreationKey;
        var auditBefore = await AuditCountAsync();

        var refused = await OutcomeAsync(() => MarkRunAsync(_requesterId, requestId, approvalKey));

        Assert.AreEqual(ChangeRequestErrorCodes.CreationKeyInUse, refused);
        Assert.AreEqual($"{ChangeRequestStatus.Approved}|{auditBefore}|0", $"{(await DetailAsync(requestId)).Summary.Status}|{await AuditCountAsync()}|{(await RunRowsAsync()).Count}");
    }

    [TestMethod]
    public async Task HomesReadOfRequestsToMarkAsRunReturnsAtMostItsCapInTheSameOrderOnTwoReads()
    {
        await SeedApprovedAsync(ChangeRequest.ListMaxCount + 1);

        var first = await AsAsync<ChangeRequestRuns, ChangeRequestListDto>(_approverId, [AppRoles.Approver], s => s.ListReadyToMarkAsync(TestContext.CancellationToken));
        var second = await AsAsync<ChangeRequestRuns, ChangeRequestListDto>(_approverId, [AppRoles.Approver], s => s.ListReadyToMarkAsync(TestContext.CancellationToken));
        var requester = await AsAsync<ChangeRequestRuns, ChangeRequestListDto>(_requesterId, [AppRoles.Requester], s => s.ListReadyToMarkAsync(TestContext.CancellationToken));

        int[] ids = [.. first.Requests.Select(r => r.ChangeRequestId)];
        Assert.AreEqual($"{ChangeRequest.ListMaxCount}|True", $"{ids.Length}|{first.MoreThanListed}");
        CollectionAssert.AreEqual(ids, second.Requests.Select(r => r.ChangeRequestId).ToArray());
        CollectionAssert.AreEqual(ids.Order().ToArray(), ids, "Oldest first.");
        Assert.IsTrue(first.Requests.All(r => r.Status == ChangeRequestStatus.Approved));
        Assert.AreEqual($"{ChangeRequest.ListMaxCount}|True", $"{requester.Requests.Count}|{requester.MoreThanListed}", "Every one is the requester's own.");
    }

    // A generated script compiles each migration as one batch, which MigrateAsync never does (DOP-150).
    [TestMethod]
    public async Task TheMigrationComesDownAndAppliesAgainAsASqlScriptOverARequestThatWasRun()
    {
        var requestId = await ApprovedAsync();
        await MarkRunAsync(_requesterId, requestId, Guid.NewGuid());
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(MigrationBeforeRuns, TestContext.CancellationToken));
        var down = await InScopeAsync<PlatformDbContext, int>(db => db.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM sys.tables WHERE [name] = N'ChangeRequestRuns'").SingleAsync(TestContext.CancellationToken));
        var script = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(db.GetService<IMigrator>().GenerateScript(MigrationBeforeRuns, RunsMigration)));

        await InScopeAsync<PlatformDbContext>(async db =>
        {
            await using var connection = new SqlConnection(db.Database.GetConnectionString());
            await connection.OpenAsync(TestContext.CancellationToken);
            foreach (var batch in Regex.Split(script, @"^\s*GO\s*$", RegexOptions.Multiline).Where(b => !string.IsNullOrWhiteSpace(b)))
            {
                await using var command = new SqlCommand(batch, connection);
                await command.ExecuteNonQueryAsync(TestContext.CancellationToken);
            }
        });

        Assert.AreEqual(0, down);
        Assert.IsTrue(
            (await InScopeAsync<PlatformDbContext, IEnumerable<string>>(db => db.Database.GetAppliedMigrationsAsync(TestContext.CancellationToken))).Last().EndsWith($"_{RunsMigration}", StringComparison.Ordinal),
            "The script recorded the migration as applied.");
        Assert.AreEqual($"{ChangeRequestStatus.Run}|0", await InScopeAsync<PlatformDbContext, string>(db => db.Set<ChangeRequest>()
            .Where(r => r.Id == requestId).Select(r => $"{r.Status}|{r.LatestVersionRuns}").SingleAsync(TestContext.CancellationToken)));
        // Later migrations (RunVerifications, DOP-191) are what Mark as run writes to now.
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(TestContext.CancellationToken));
        var next = await ApprovedAsync();
        await MarkRunAsync(_requesterId, next, Guid.NewGuid());
        Assert.AreEqual(next, Assert.ContainsSingle(await InScopeAsync<PlatformDbContext, List<int>>(db => db.Set<ChangeRequestRun>().Select(r => r.ChangeRequestId).ToListAsync(TestContext.CancellationToken))));
    }

    private async Task<int> ApprovedAsync(string instanceName = "stbilling01")
    {
        var requestId = await SubmittedAsync(instanceName);
        await DecideAsync(_approverId, requestId, Guid.NewGuid(), approve: true);
        return requestId;
    }

    private Task MarkRunAsync(int userId, int requestId, Guid key, string[]? roles = null) =>
        AsUserAsync(userId, roles ?? [AppRoles.Requester], async services =>
            await services.GetRequiredService<ChangeRequestRuns>().MarkRunAsync(new(key, requestId, await VersionOfAsync(requestId)), TestContext.CancellationToken));

    private Task<List<string>> RunRowsAsync() =>
        InScopeAsync<PlatformDbContext, List<string>>(async db => [.. (await db.Set<ChangeRequestRun>().OrderBy(r => r.Id).ToListAsync(TestContext.CancellationToken))
            .Select(r => $"{r.ChangeRequestId}|{r.VersionNumber}|{r.BundleHash}|{r.Attempt}|{r.MarkedByUserId}|{r.MarkedAtUtc}|{r.MarkedAtUtc?.Offset}")]);

    private Task<List<int>> SeedApprovedAsync(int count) => SeedAsync(count, "stcap", verified: false);

    // Straight through the aggregate. A decision is saved alone: EF inserts several rows with MERGE, which an append-only ledger refuses.
    // Each save stamps the rows it changed with the test's clock as it stands.
    private async Task<List<int>> SeedAsync(int count, string namePrefix, bool verified)
    {
        List<int> ids = [];
        await AsUserAsync(_requesterId, [AppRoles.Requester], async services =>
        {
            var project = (await services.GetRequiredService<IProjectRepository>().GetForUpdateAsync(_projectId, TestContext.CancellationToken))!;
            var requests = services.GetRequiredService<IChangeRequestRepository>();
            var unitOfWork = services.GetRequiredService<IUnitOfWork>();
            var made = Enumerable.Range(0, count)
                .Select(i => ChangeRequest.Create(Guid.NewGuid(), project, _environmentId, BlueprintRegistry.StoragePrivate.Key, $"{namePrefix}{i:D3}", _requesterId))
                .ToList();
            made.ForEach(requests.Add);
            await unitOfWork.SaveAsync(TestContext.CancellationToken);
            var hash = new string('d', 64);
            foreach (var request in made)
            {
                request.AddVersion(request.Version, Guid.NewGuid(), _requesterId, hash, [], At);
                request.Submit(request.Version);
            }

            await unitOfWork.SaveAsync(TestContext.CancellationToken);
            foreach (var request in made)
            {
                request.Approve(request.Version, Guid.NewGuid(), _approverId, hash, isProduction: false, At);
                await unitOfWork.SaveAsync(TestContext.CancellationToken);
            }

            if (verified)
            {
                foreach (var request in made)
                {
                    request.MarkRun(request.Version, Guid.NewGuid(), _requesterId, approvals: 1, isProduction: false, At);
                    request.MarkVerified(request.Version);
                }

                await unitOfWork.SaveAsync(TestContext.CancellationToken);
            }

            ids = [.. made.Select(r => r.Id)];
        });
        return ids;
    }
}
