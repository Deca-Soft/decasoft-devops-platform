using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PreviewRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PreviewRunId",
                table: "AuditEntries",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PreviewRuns",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CreationKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ChangeRequestId = table.Column<int>(type: "int", nullable: false),
                    VersionNumber = table.Column<int>(type: "int", nullable: false),
                    BundleHash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    RequestedByUserId = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    QueuedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ExpiresAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    StartedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    FinishedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ClaimKey = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Deployment = table.Column<string>(type: "nvarchar(max)", maxLength: 65536, nullable: false),
                    CreateCount = table.Column<int>(type: "int", nullable: false),
                    DeleteCount = table.Column<int>(type: "int", nullable: false),
                    DeployCount = table.Column<int>(type: "int", nullable: false),
                    IgnoreCount = table.Column<int>(type: "int", nullable: false),
                    ModifyCount = table.Column<int>(type: "int", nullable: false),
                    NoChangeCount = table.Column<int>(type: "int", nullable: false),
                    UnsupportedCount = table.Column<int>(type: "int", nullable: false),
                    UnknownCount = table.Column<int>(type: "int", nullable: false),
                    HasDelete = table.Column<bool>(type: "bit", nullable: false),
                    ChangesOmitted = table.Column<int>(type: "int", nullable: false),
                    FailureCode = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    AzureErrorCode = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true),
                    Version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PreviewRuns", x => x.Id);
                    table.CheckConstraint("CK_PreviewRuns_AzureErrorCode", "[AzureErrorCode] NOT LIKE '%[^A-Za-z0-9._:-]%' COLLATE Latin1_General_100_BIN2");
                    table.CheckConstraint("CK_PreviewRuns_BundleHash", "[BundleHash] NOT LIKE '%[^0-9a-f]%' COLLATE Latin1_General_100_BIN2");
                    table.CheckConstraint("CK_PreviewRuns_FailureCode", "[FailureCode] NOT LIKE '%[^a-z0-9._]%' COLLATE Latin1_General_100_BIN2");
                    table.CheckConstraint("CK_PreviewRuns_HasDelete", "([HasDelete] = 1 AND [DeleteCount] > 0) OR ([HasDelete] = 0 AND [DeleteCount] = 0)");
                    table.CheckConstraint("CK_PreviewRuns_Status", "[Status] COLLATE Latin1_General_100_BIN2 IN (N'Queued', N'Running', N'Succeeded', N'Failed')");
                    table.ForeignKey(
                        name: "FK_PreviewRuns_ChangeRequestVersions_ChangeRequestId_VersionNumber_BundleHash",
                        columns: x => new { x.ChangeRequestId, x.VersionNumber, x.BundleHash },
                        principalTable: "ChangeRequestVersions",
                        principalColumns: new[] { "ChangeRequestId", "Number", "BundleHash" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PreviewRuns_Users_RequestedByUserId",
                        column: x => x.RequestedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PreviewRunChanges",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PreviewRunId = table.Column<int>(type: "int", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    ResourceId = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PreviewRunChanges", x => x.Id);
                    table.CheckConstraint("CK_PreviewRunChanges_Kind", "[Kind] COLLATE Latin1_General_100_BIN2 IN (N'Create', N'Delete', N'Deploy', N'Ignore', N'Modify', N'NoChange', N'Unsupported', N'Unknown')");
                    table.ForeignKey(
                        name: "FK_PreviewRunChanges_PreviewRuns_PreviewRunId",
                        column: x => x.PreviewRunId,
                        principalTable: "PreviewRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PreviewRunChanges_PreviewRunId_Id",
                table: "PreviewRunChanges",
                columns: new[] { "PreviewRunId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_PreviewRuns_ChangeRequestId_VersionNumber_BundleHash",
                table: "PreviewRuns",
                columns: new[] { "ChangeRequestId", "VersionNumber", "BundleHash" });

            migrationBuilder.CreateIndex(
                name: "IX_PreviewRuns_ChangeRequestId_VersionNumber_Id",
                table: "PreviewRuns",
                columns: new[] { "ChangeRequestId", "VersionNumber", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_PreviewRuns_Queued",
                table: "PreviewRuns",
                column: "Id",
                filter: "[Status] = N'Queued'")
                .Annotation("SqlServer:Include", new[] { "ExpiresAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PreviewRuns_RequestedByUserId",
                table: "PreviewRuns",
                column: "RequestedByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_PreviewRuns_ClaimKey",
                table: "PreviewRuns",
                column: "ClaimKey",
                unique: true,
                filter: "[ClaimKey] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_PreviewRuns_CreationKey",
                table: "PreviewRuns",
                column: "CreationKey",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PreviewRunChanges");

            migrationBuilder.DropTable(
                name: "PreviewRuns");

            migrationBuilder.DropColumn(
                name: "PreviewRunId",
                table: "AuditEntries");
        }
    }
}
