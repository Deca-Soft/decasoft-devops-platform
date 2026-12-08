using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PreviewNotFinished : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Updating PreviewRuns touches its filtered indexes, which need it; sqlcmd without -I turns it off.
            migrationBuilder.Sql("SET QUOTED_IDENTIFIER ON;");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PreviewRuns_Status",
                table: "PreviewRuns");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Notifications_Type",
                table: "Notifications");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PreviewRuns_Status",
                table: "PreviewRuns",
                sql: "[Status] COLLATE Latin1_General_100_BIN2 IN (N'Queued', N'Running', N'Succeeded', N'Failed', N'NotFinished')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Notifications_Type",
                table: "Notifications",
                sql: "[Type] COLLATE Latin1_General_100_BIN2 IN (N'ApprovalNeeded', N'Approved', N'Rejected', N'SecondApprovalNeeded', N'PreviewSucceeded', N'PreviewFailed', N'CancelledByAdmin', N'PreviewNotFinished')");

            // Only an expiry sweep wrote Failed on a run no pass started. A started run's timeout can't be told from a real one, so it stays.
            migrationBuilder.Sql(
                """
                UPDATE [PreviewRuns] SET [Status] = N'NotFinished', [FailureCode] = 'previews.not_started'
                WHERE [Status] = N'Failed' AND [FailureCode] = 'previews.timed_out' AND [StartedAtUtc] IS NULL;
                """);
            migrationBuilder.Sql(
                """
                UPDATE n SET [Type] = N'PreviewNotFinished'
                FROM [Notifications] AS n
                INNER JOIN [PreviewRuns] AS r ON r.[Id] = n.[SourceId]
                WHERE n.[SourceKind] = N'PreviewRun' AND n.[Type] = N'PreviewFailed' AND r.[Status] = N'NotFinished';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET QUOTED_IDENTIFIER ON;");

            // The old constraints know no NotFinished: such runs and their notifications go back to what the old code wrote.
            migrationBuilder.Sql(
                """
                UPDATE [Notifications] SET [Type] = N'PreviewFailed'
                WHERE [SourceKind] = N'PreviewRun' AND [Type] = N'PreviewNotFinished';
                """);
            migrationBuilder.Sql(
                """
                UPDATE [PreviewRuns] SET [Status] = N'Failed', [FailureCode] = 'previews.timed_out'
                WHERE [Status] = N'NotFinished';
                """);

            migrationBuilder.DropCheckConstraint(
                name: "CK_PreviewRuns_Status",
                table: "PreviewRuns");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Notifications_Type",
                table: "Notifications");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PreviewRuns_Status",
                table: "PreviewRuns",
                sql: "[Status] COLLATE Latin1_General_100_BIN2 IN (N'Queued', N'Running', N'Succeeded', N'Failed')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Notifications_Type",
                table: "Notifications",
                sql: "[Type] COLLATE Latin1_General_100_BIN2 IN (N'ApprovalNeeded', N'Approved', N'Rejected', N'SecondApprovalNeeded', N'PreviewSucceeded', N'PreviewFailed', N'CancelledByAdmin')");
        }
    }
}
