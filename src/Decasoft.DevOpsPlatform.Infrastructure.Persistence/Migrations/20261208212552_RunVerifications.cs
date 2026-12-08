using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RunVerifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The filtered indexes on RunVerifications need it for every write; sqlcmd without -I turns it off.
            migrationBuilder.Sql("SET QUOTED_IDENTIFIER ON;");

            migrationBuilder.AddUniqueConstraint(
                name: "AK_ChangeRequestRuns_ChangeRequestId_VersionNumber_Attempt_BundleHash",
                table: "ChangeRequestRuns",
                columns: new[] { "ChangeRequestId", "VersionNumber", "Attempt", "BundleHash" });

            migrationBuilder.CreateTable(
                name: "RunVerifications",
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
                    FinishedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ClaimKey = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DifferenceCount = table.Column<int>(type: "int", nullable: false),
                    NotComparableCount = table.Column<int>(type: "int", nullable: false),
                    NoDifferenceCount = table.Column<int>(type: "int", nullable: false),
                    NotComparedCount = table.Column<int>(type: "int", nullable: false),
                    ChangesOmitted = table.Column<int>(type: "int", nullable: false),
                    StackFound = table.Column<bool>(type: "bit", nullable: true),
                    StackProvisioningState = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true),
                    AppliedCount = table.Column<int>(type: "int", nullable: false),
                    FailedCount = table.Column<int>(type: "int", nullable: false),
                    StackResourcesOmitted = table.Column<int>(type: "int", nullable: false),
                    TemplateHashCheck = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    FailureCode = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    AzureErrorCode = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true),
                    Version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RunVerifications", x => x.Id);
                    table.CheckConstraint("CK_RunVerifications_AzureErrorCode", "[AzureErrorCode] NOT LIKE '%[^A-Za-z0-9._:-]%' COLLATE Latin1_General_100_BIN2");
                    table.CheckConstraint("CK_RunVerifications_BundleHash", "[BundleHash] NOT LIKE '%[^0-9a-f]%' COLLATE Latin1_General_100_BIN2");
                    table.CheckConstraint("CK_RunVerifications_FailureCode", "[FailureCode] NOT LIKE '%[^a-z0-9._]%' COLLATE Latin1_General_100_BIN2");
                    table.CheckConstraint("CK_RunVerifications_StackProvisioningState", "[StackProvisioningState] NOT LIKE '%[^A-Za-z0-9._:-]%' COLLATE Latin1_General_100_BIN2");
                    table.CheckConstraint("CK_RunVerifications_Status", "[Status] COLLATE Latin1_General_100_BIN2 IN (N'Queued', N'Running', N'Verified', N'Differences', N'CouldNotVerify', N'NotFinished')");
                    table.CheckConstraint("CK_RunVerifications_TemplateHashCheck", "[TemplateHashCheck] NOT LIKE '%[^a-z0-9._]%' COLLATE Latin1_General_100_BIN2");
                    table.ForeignKey(
                        name: "FK_RunVerifications_ChangeRequestRuns_ChangeRequestId_VersionNumber_Attempt_BundleHash",
                        columns: x => new { x.ChangeRequestId, x.VersionNumber, x.Attempt, x.BundleHash },
                        principalTable: "ChangeRequestRuns",
                        principalColumns: new[] { "ChangeRequestId", "VersionNumber", "Attempt", "BundleHash" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RunVerifications_Users_RequestedByUserId",
                        column: x => x.RequestedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RunVerificationChanges",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RunVerificationId = table.Column<int>(type: "int", nullable: false),
                    ResourceId = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    PropertyPath = table.Column<string>(type: "nvarchar(1024)", maxLength: 1024, nullable: true),
                    PropertyChange = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RunVerificationChanges", x => x.Id);
                    table.CheckConstraint("CK_RunVerificationChanges_Kind", "[Kind] COLLATE Latin1_General_100_BIN2 IN (N'Create', N'Delete', N'Deploy', N'Ignore', N'Modify', N'NoChange', N'Unsupported', N'Unknown')");
                    table.CheckConstraint("CK_RunVerificationChanges_Property", "([PropertyPath] IS NULL AND [PropertyChange] IS NULL) OR ([PropertyPath] IS NOT NULL AND [PropertyChange] IS NOT NULL)");
                    table.CheckConstraint("CK_RunVerificationChanges_PropertyChange", "[PropertyChange] COLLATE Latin1_General_100_BIN2 IN (N'Create', N'Delete', N'Modify', N'Array', N'NoEffect')");
                    table.ForeignKey(
                        name: "FK_RunVerificationChanges_RunVerifications_RunVerificationId",
                        column: x => x.RunVerificationId,
                        principalTable: "RunVerifications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RunVerificationStackResources",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RunVerificationId = table.Column<int>(type: "int", nullable: false),
                    ResourceId = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false),
                    State = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    ErrorCode = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RunVerificationStackResources", x => x.Id);
                    table.CheckConstraint("CK_RunVerificationStackResources_ErrorCode", "[ErrorCode] NOT LIKE '%[^A-Za-z0-9._:-]%' COLLATE Latin1_General_100_BIN2");
                    table.CheckConstraint("CK_RunVerificationStackResources_State", "[State] COLLATE Latin1_General_100_BIN2 IN (N'Applied', N'Failed')");
                    table.ForeignKey(
                        name: "FK_RunVerificationStackResources_RunVerifications_RunVerificationId",
                        column: x => x.RunVerificationId,
                        principalTable: "RunVerifications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RunVerificationChanges_RunVerificationId_Id",
                table: "RunVerificationChanges",
                columns: new[] { "RunVerificationId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_RunVerifications_ChangeRequestId_Id",
                table: "RunVerifications",
                columns: new[] { "ChangeRequestId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_RunVerifications_ChangeRequestId_VersionNumber_Attempt_BundleHash",
                table: "RunVerifications",
                columns: new[] { "ChangeRequestId", "VersionNumber", "Attempt", "BundleHash" });

            migrationBuilder.CreateIndex(
                name: "IX_RunVerifications_Open",
                table: "RunVerifications",
                column: "Id",
                filter: "[Status] IN (N'Queued', N'Running')")
                .Annotation("SqlServer:Include", new[] { "Status", "ExpiresAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_RunVerifications_RequestedByUserId",
                table: "RunVerifications",
                column: "RequestedByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_RunVerifications_ClaimKey",
                table: "RunVerifications",
                column: "ClaimKey",
                unique: true,
                filter: "[ClaimKey] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_RunVerifications_CreationKey",
                table: "RunVerifications",
                column: "CreationKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_RunVerifications_OpenPerRequest",
                table: "RunVerifications",
                column: "ChangeRequestId",
                unique: true,
                filter: "[Status] IN (N'Queued', N'Running')");

            migrationBuilder.CreateIndex(
                name: "IX_RunVerificationStackResources_RunVerificationId_Id",
                table: "RunVerificationStackResources",
                columns: new[] { "RunVerificationId", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET QUOTED_IDENTIFIER ON;");

            migrationBuilder.DropTable(
                name: "RunVerificationChanges");

            migrationBuilder.DropTable(
                name: "RunVerificationStackResources");

            migrationBuilder.DropTable(
                name: "RunVerifications");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_ChangeRequestRuns_ChangeRequestId_VersionNumber_Attempt_BundleHash",
                table: "ChangeRequestRuns");
        }
    }
}
