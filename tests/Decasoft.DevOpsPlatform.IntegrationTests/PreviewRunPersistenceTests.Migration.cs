using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// The migration that adds the not-finished states (DOP-139), down and up, with the rows it rewrites.
public sealed partial class PreviewRunPersistenceTests
{
    private const string MarkAsRunMigration = "20261208173836_MarkAsRun";
    private const string NotFinishedMigration = "PreviewNotFinished";

    [TestMethod]
    public async Task TheNotFinishedMigrationComesDownWithNotFinishedRunsAndTheirNotificationsAndGoesUpAgain()
    {
        var interrupted = await QueueAsync();
        await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken));
        _time.Advance(PreviewRun.Timeout);
        var notStarted = await QueueAsync();
        _time.Advance(PreviewRun.Timeout);
        await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken));
        var before = await RunsAndNotificationsAsync();

        await MigrateToAsync(MarkAsRunMigration);
        var down = await RunsAndNotificationsAsync();
        await MigrateToAsync(null);
        var up = await RunsAndNotificationsAsync();

        Assert.AreEqual(
            $"{interrupted} NotFinished previews.interrupted PreviewNotFinished;{notStarted} NotFinished previews.not_started PreviewNotFinished",
            before,
            "Arranged: both runs expired as not finished.");
        Assert.AreEqual($"{interrupted} Failed previews.timed_out PreviewFailed;{notStarted} Failed previews.timed_out PreviewFailed", down);
        Assert.AreEqual(
            $"{interrupted} Failed previews.timed_out PreviewFailed;{notStarted} NotFinished previews.not_started PreviewNotFinished",
            up,
            "Up again tells only the run that never started from a real timeout.");
    }

    // A generated script compiles each migration as one batch, which MigrateAsync never does (DOP-150).
    [TestMethod]
    [DataRow(false, DisplayName = "Applied by the migrator")]
    [DataRow(true, DisplayName = "Applied as a SQL script")]
    public async Task UpRewritesOnlyTheTimeoutsOfRunsThatNeverStartedAndTheirNotifications(bool asScript)
    {
        await MigrateToAsync(MarkAsRunMigration);
        var neverStarted = await InsertFailedRunAsync(PreviewFailureCodes.TimedOut, started: false);
        var started = await InsertFailedRunAsync(PreviewFailureCodes.TimedOut, started: true);
        var refused = await InsertFailedRunAsync(PreviewFailureCodes.AzureError, started: true);

        if (asScript)
        {
            await ApplyScriptAsync(MarkAsRunMigration, NotFinishedMigration);
        }
        else
        {
            await MigrateToAsync(NotFinishedMigration);
        }

        Assert.AreEqual(
            $"{neverStarted} NotFinished previews.not_started PreviewNotFinished;{started} Failed previews.timed_out PreviewFailed;{refused} Failed previews.azure_error PreviewFailed",
            await RunsAndNotificationsAsync());
        Assert.IsTrue(
            (await InScopeAsync<PlatformDbContext, IEnumerable<string>>(db => db.Database.GetAppliedMigrationsAsync(TestContext.CancellationToken))).Last().EndsWith($"_{NotFinishedMigration}", StringComparison.Ordinal),
            "The migration was recorded as applied.");
    }

    private Task MigrateToAsync(string? migration) =>
        InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(migration, TestContext.CancellationToken));

    private Task ApplyScriptAsync(string from, string to) =>
        InScopeAsync<PlatformDbContext>(async db =>
        {
            var script = db.GetService<IMigrator>().GenerateScript(from, to);
            await using var connection = new SqlConnection(db.Database.GetConnectionString());
            await connection.OpenAsync(TestContext.CancellationToken);
            // As sqlcmd runs a script without -I; the UPDATEs on PreviewRuns fail with it off because of its filtered indexes.
            await using (var sqlcmdDefault = new SqlCommand("SET QUOTED_IDENTIFIER OFF;", connection))
            {
                await sqlcmdDefault.ExecuteNonQueryAsync(TestContext.CancellationToken);
            }

            foreach (var batch in Regex.Split(script, @"^\s*GO\s*$", RegexOptions.Multiline).Where(b => !string.IsNullOrWhiteSpace(b)))
            {
                await using var command = new SqlCommand(batch, connection);
                await command.ExecuteNonQueryAsync(TestContext.CancellationToken);
            }
        });

    // A run the job finished as failed before this migration, with its requester's notification, as the old code wrote both.
    private async Task<int> InsertFailedRunAsync(string failureCode, bool started)
    {
        var startedAt = started ? "SYSDATETIMEOFFSET()" : "NULL";
        await SqlAsync(
            $"""
            INSERT INTO [PreviewRuns] ([CreationKey], [ChangeRequestId], [VersionNumber], [BundleHash], [RequestedByUserId], [Status], [QueuedAtUtc], [ExpiresAtUtc],
                [StartedAtUtc], [FinishedAtUtc], [FailureCode], [Deployment], [CreateCount], [DeleteCount], [DeployCount], [IgnoreCount], [ModifyCount], [NoChangeCount],
                [UnsupportedCount], [UnknownCount], [HasDelete], [ChangesOmitted], [Version])
            VALUES (NEWID(), {_requestId}, 1, '{_bundleHash}', {_requesterId}, N'Failed', SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(),
                {startedAt}, SYSDATETIMEOFFSET(), '{failureCode}', N'x', 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2);
            """);
        var previewRunId = await ScalarAsync<int>("SELECT MAX([Id]) AS [Value] FROM [PreviewRuns]");
        await SqlAsync(
            $"""
            INSERT INTO [Notifications] ([RecipientUserId], [Type], [ChangeRequestId], [SourceKind], [SourceId], [CreatedAtUtc])
            VALUES ({_requesterId}, N'{nameof(NotificationType.PreviewFailed)}', {_requestId}, N'{nameof(NotificationSource.PreviewRun)}', {previewRunId}, SYSDATETIMEOFFSET());
            """);
        return previewRunId;
    }

    private Task<string> RunsAndNotificationsAsync() =>
        InScopeAsync<PlatformDbContext, string>(async db => string.Join(';', await db.Database.SqlQueryRaw<string>(
            """
            SELECT CONCAT(r.[Id], ' ', r.[Status], ' ', r.[FailureCode], ' ', n.[Type]) AS [Value]
            FROM [PreviewRuns] AS r
            JOIN [Notifications] AS n ON n.[SourceKind] = N'PreviewRun' AND n.[SourceId] = r.[Id]
            ORDER BY r.[Id]
            """).ToListAsync(TestContext.CancellationToken)));
}
