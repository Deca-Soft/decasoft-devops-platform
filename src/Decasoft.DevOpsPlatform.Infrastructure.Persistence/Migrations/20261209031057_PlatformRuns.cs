using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PlatformRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // sqlcmd without -I turns it off, and the scripts run that way (DOP-150); the filtered indexes below need it on.
            migrationBuilder.Sql("SET QUOTED_IDENTIFIER ON;");

            migrationBuilder.AddColumn<int>(
                name: "Kind",
                table: "ChangeRequestRuns",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PlatformRuns",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CreationKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ChangeRequestId = table.Column<int>(type: "int", nullable: false),
                    VersionNumber = table.Column<int>(type: "int", nullable: false),
                    Attempt = table.Column<int>(type: "int", nullable: false),
                    BundleHash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    RequestedByUserId = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    QueuedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ExpiresAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    StartedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    DeploymentSentAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    FinishedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ClaimKey = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Outcome = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    AzureErrorCode = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true),
                    Version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlatformRuns", x => x.Id);
                    table.CheckConstraint("CK_PlatformRuns_AzureErrorCode", "[AzureErrorCode] NOT LIKE '%[^A-Za-z0-9._:-]%' COLLATE Latin1_General_100_BIN2");
                    table.CheckConstraint("CK_PlatformRuns_BundleHash", "[BundleHash] NOT LIKE '%[^0-9a-f]%' COLLATE Latin1_General_100_BIN2");
                    table.CheckConstraint("CK_PlatformRuns_Ended", "([Status] IN (N'Queued', N'Running') AND [Outcome] IS NULL) OR ([Status] IN (N'Finished', N'NotFinished') AND [Outcome] IS NOT NULL)");
                    table.CheckConstraint("CK_PlatformRuns_Outcome", "[Outcome] NOT LIKE '%[^a-z0-9._]%' COLLATE Latin1_General_100_BIN2");
                    table.CheckConstraint("CK_PlatformRuns_Status", "[Status] COLLATE Latin1_General_100_BIN2 IN (N'Queued', N'Running', N'Finished', N'NotFinished')");
                    table.ForeignKey(
                        name: "FK_PlatformRuns_ChangeRequestRuns_ChangeRequestId_VersionNumber_Attempt_BundleHash",
                        columns: x => new { x.ChangeRequestId, x.VersionNumber, x.Attempt, x.BundleHash },
                        principalTable: "ChangeRequestRuns",
                        principalColumns: new[] { "ChangeRequestId", "VersionNumber", "Attempt", "BundleHash" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PlatformRuns_Users_RequestedByUserId",
                        column: x => x.RequestedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            // A SQL script runs the whole migration as one batch, which is compiled before the column above exists; EXEC compiles
            // each statement only when it runs (DOP-150). Every run marked before DOP-170 was marked by hand.
            migrationBuilder.Sql("EXEC(N'UPDATE [ChangeRequestRuns] SET [Kind] = 1 WHERE [MarkedAtUtc] IS NOT NULL');");
            migrationBuilder.Sql(
                "EXEC(N'ALTER TABLE [ChangeRequestRuns] ADD CONSTRAINT [CK_ChangeRequestRuns_Kind] CHECK (([MarkedAtUtc] IS NULL AND [Kind] IS NULL) OR ([MarkedAtUtc] IS NOT NULL AND [Kind] IN (1, 2)))');");

            migrationBuilder.CreateIndex(
                name: "IX_PlatformRuns_ChangeRequestId_Id",
                table: "PlatformRuns",
                columns: new[] { "ChangeRequestId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_PlatformRuns_ChangeRequestId_VersionNumber_Attempt_BundleHash",
                table: "PlatformRuns",
                columns: new[] { "ChangeRequestId", "VersionNumber", "Attempt", "BundleHash" });

            migrationBuilder.CreateIndex(
                name: "IX_PlatformRuns_Open",
                table: "PlatformRuns",
                column: "Id",
                filter: "[Status] IN (N'Queued', N'Running')")
                .Annotation("SqlServer:Include", new[] { "Status", "ExpiresAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PlatformRuns_RequestedByUserId",
                table: "PlatformRuns",
                column: "RequestedByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_PlatformRuns_ClaimKey",
                table: "PlatformRuns",
                column: "ClaimKey",
                unique: true,
                filter: "[ClaimKey] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_PlatformRuns_CreationKey",
                table: "PlatformRuns",
                column: "CreationKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_PlatformRuns_OpenPerRequest",
                table: "PlatformRuns",
                column: "ChangeRequestId",
                unique: true,
                filter: "[Status] IN (N'Queued', N'Running')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PlatformRuns");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ChangeRequestRuns_Kind",
                table: "ChangeRequestRuns");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "ChangeRequestRuns");
        }
    }
}
