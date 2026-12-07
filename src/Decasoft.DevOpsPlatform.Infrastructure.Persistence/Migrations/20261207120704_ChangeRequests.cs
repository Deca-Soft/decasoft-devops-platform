using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChangeRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // AuditEntries is a ledger table: only nullable columns can be added to it
            // (https://learn.microsoft.com/sql/relational-databases/security/ledger/ledger-limits#adding-columns).
            migrationBuilder.AddColumn<string>(
                name: "BundleHash",
                table: "AuditEntries",
                type: "char(64)",
                unicode: false,
                fixedLength: true,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ChangeRequestId",
                table: "AuditEntries",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ChangeRequestVersion",
                table: "AuditEntries",
                type: "int",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_AuditEntries_BundleHash",
                table: "AuditEntries",
                sql: "[BundleHash] NOT LIKE '%[^0-9a-f]%' COLLATE Latin1_General_100_BIN2");

            migrationBuilder.AddUniqueConstraint(
                name: "AK_Environments_Id_ProjectId",
                table: "Environments",
                columns: new[] { "Id", "ProjectId" });

            migrationBuilder.CreateTable(
                name: "ChangeRequests",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CreationKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    EnvironmentId = table.Column<int>(type: "int", nullable: false),
                    StackName = table.Column<string>(type: "nvarchar(90)", maxLength: 90, nullable: false),
                    StackKey = table.Column<string>(type: "nvarchar(90)", maxLength: 90, nullable: false, collation: "Latin1_General_100_BIN2"),
                    RequesterUserId = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    VersionCount = table.Column<int>(type: "int", nullable: false),
                    LatestBundleHash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: true),
                    PeriodEnd = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodEndColumn", true),
                    PeriodStart = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodStartColumn", true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedByUserId = table.Column<int>(type: "int", nullable: false),
                    ModifiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ModifiedByUserId = table.Column<int>(type: "int", nullable: true),
                    Version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChangeRequests", x => x.Id);
                    table.UniqueConstraint("AK_ChangeRequests_Id_RequesterUserId", x => new { x.Id, x.RequesterUserId });
                    table.ForeignKey(
                        name: "FK_ChangeRequests_Environments_EnvironmentId_ProjectId",
                        columns: x => new { x.EnvironmentId, x.ProjectId },
                        principalTable: "Environments",
                        principalColumns: new[] { "Id", "ProjectId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ChangeRequests_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ChangeRequests_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ChangeRequests_Users_ModifiedByUserId",
                        column: x => x.ModifiedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ChangeRequests_Users_RequesterUserId",
                        column: x => x.RequesterUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.CheckConstraint("CK_ChangeRequests_LatestBundleHash", "[LatestBundleHash] NOT LIKE '%[^0-9a-f]%' COLLATE Latin1_General_100_BIN2");
                    table.CheckConstraint("CK_ChangeRequests_RequesterIsCreator", "[RequesterUserId] = [CreatedByUserId]");
                    table.CheckConstraint("CK_ChangeRequests_Status", "[Status] COLLATE Latin1_General_100_BIN2 IN (N'Draft', N'Submitted', N'Approved', N'Rejected', N'Cancelled', N'Run', N'Verified')");
                })
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "ChangeRequestsHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", null)
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "PeriodEnd")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "PeriodStart");

            migrationBuilder.CreateTable(
                name: "ChangeRequestVersions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ChangeRequestId = table.Column<int>(type: "int", nullable: false),
                    CreationKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Number = table.Column<int>(type: "int", nullable: false),
                    BundleHash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    AuthorUserId = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    SupersededAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChangeRequestVersions", x => x.Id);
                    table.UniqueConstraint("AK_ChangeRequestVersions_ChangeRequestId_Number_BundleHash", x => new { x.ChangeRequestId, x.Number, x.BundleHash });
                    table.ForeignKey(
                        name: "FK_ChangeRequestVersions_ChangeRequests_ChangeRequestId",
                        column: x => x.ChangeRequestId,
                        principalTable: "ChangeRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ChangeRequestVersions_Users_AuthorUserId",
                        column: x => x.AuthorUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.CheckConstraint("CK_ChangeRequestVersions_BundleHash", "[BundleHash] NOT LIKE '%[^0-9a-f]%' COLLATE Latin1_General_100_BIN2");
                });

            // The same table EF would create, as an append-only ledger: decisions are insert-only and EF has no ledger API
            // (docs/20 §1). A ledger table can't be converted later, and later changes may only add nullable columns.
            migrationBuilder.Sql("""
                CREATE TABLE [ChangeRequestDecisions] (
                    [Id] int NOT NULL IDENTITY(1, 1),
                    [ChangeRequestId] int NOT NULL,
                    [CreationKey] uniqueidentifier NOT NULL,
                    [Outcome] nvarchar(16) NOT NULL,
                    [VersionNumber] int NOT NULL,
                    [BundleHash] char(64) NOT NULL,
                    [ApproverUserId] int NOT NULL,
                    [RequesterUserId] int NOT NULL,
                    [DecidedAtUtc] datetimeoffset NOT NULL,
                    CONSTRAINT [PK_ChangeRequestDecisions] PRIMARY KEY ([Id]),
                    CONSTRAINT [CK_ChangeRequestDecisions_ApproverIsNotRequester] CHECK ([ApproverUserId] <> [RequesterUserId]),
                    CONSTRAINT [CK_ChangeRequestDecisions_BundleHash] CHECK ([BundleHash] NOT LIKE '%[^0-9a-f]%' COLLATE Latin1_General_100_BIN2),
                    CONSTRAINT [CK_ChangeRequestDecisions_Outcome] CHECK ([Outcome] COLLATE Latin1_General_100_BIN2 IN (N'Approved', N'Rejected')),
                    CONSTRAINT [FK_ChangeRequestDecisions_ChangeRequests_ChangeRequestId_RequesterUserId] FOREIGN KEY ([ChangeRequestId], [RequesterUserId]) REFERENCES [ChangeRequests] ([Id], [RequesterUserId]),
                    CONSTRAINT [FK_ChangeRequestDecisions_ChangeRequestVersions_ChangeRequestId_VersionNumber_BundleHash] FOREIGN KEY ([ChangeRequestId], [VersionNumber], [BundleHash]) REFERENCES [ChangeRequestVersions] ([ChangeRequestId], [Number], [BundleHash]),
                    CONSTRAINT [FK_ChangeRequestDecisions_Users_ApproverUserId] FOREIGN KEY ([ApproverUserId]) REFERENCES [Users] ([Id])
                )
                WITH (LEDGER = ON (APPEND_ONLY = ON));
                """);

            migrationBuilder.CreateTable(
                name: "ChangeRequestParameters",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ChangeRequestVersionId = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Provenance = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChangeRequestParameters", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ChangeRequestParameters_ChangeRequestVersions_ChangeRequestVersionId",
                        column: x => x.ChangeRequestVersionId,
                        principalTable: "ChangeRequestVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.CheckConstraint("CK_ChangeRequestParameters_Provenance", "[Provenance] COLLATE Latin1_General_100_BIN2 IN (N'Person')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntries_ChangeRequestId_Id",
                table: "AuditEntries",
                columns: new[] { "ChangeRequestId", "Id" },
                filter: "[ChangeRequestId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ChangeRequestDecisions_ApproverUserId",
                table: "ChangeRequestDecisions",
                column: "ApproverUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ChangeRequestDecisions_ChangeRequestId_RequesterUserId",
                table: "ChangeRequestDecisions",
                columns: new[] { "ChangeRequestId", "RequesterUserId" });

            migrationBuilder.CreateIndex(
                name: "IX_ChangeRequestDecisions_ChangeRequestId_VersionNumber_BundleHash",
                table: "ChangeRequestDecisions",
                columns: new[] { "ChangeRequestId", "VersionNumber", "BundleHash" });

            migrationBuilder.CreateIndex(
                name: "UX_ChangeRequestDecisions_CreationKey",
                table: "ChangeRequestDecisions",
                column: "CreationKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_ChangeRequestParameters_ChangeRequestVersionId_Name",
                table: "ChangeRequestParameters",
                columns: new[] { "ChangeRequestVersionId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ChangeRequests_CreatedByUserId",
                table: "ChangeRequests",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ChangeRequests_EnvironmentId_ProjectId",
                table: "ChangeRequests",
                columns: new[] { "EnvironmentId", "ProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_ChangeRequests_ModifiedByUserId",
                table: "ChangeRequests",
                column: "ModifiedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ChangeRequests_ProjectId_Id",
                table: "ChangeRequests",
                columns: new[] { "ProjectId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_ChangeRequests_RequesterUserId",
                table: "ChangeRequests",
                column: "RequesterUserId");

            migrationBuilder.CreateIndex(
                name: "UX_ChangeRequests_CreationKey",
                table: "ChangeRequests",
                column: "CreationKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_ChangeRequests_EnvironmentId_StackKey_Open",
                table: "ChangeRequests",
                columns: new[] { "EnvironmentId", "StackKey" },
                unique: true,
                filter: "[Status] IN (N'Draft', N'Submitted', N'Approved')");

            migrationBuilder.CreateIndex(
                name: "IX_ChangeRequestVersions_AuthorUserId",
                table: "ChangeRequestVersions",
                column: "AuthorUserId");

            migrationBuilder.CreateIndex(
                name: "UX_ChangeRequestVersions_ChangeRequestId_Number",
                table: "ChangeRequestVersions",
                columns: new[] { "ChangeRequestId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_ChangeRequestVersions_CreationKey",
                table: "ChangeRequestVersions",
                column: "CreationKey",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ChangeRequestDecisions");

            migrationBuilder.DropTable(
                name: "ChangeRequestParameters");

            migrationBuilder.DropTable(
                name: "ChangeRequestVersions");

            migrationBuilder.DropTable(
                name: "ChangeRequests")
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "ChangeRequestsHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", null)
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "PeriodEnd")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "PeriodStart");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_Environments_Id_ProjectId",
                table: "Environments");

            migrationBuilder.DropIndex(
                name: "IX_AuditEntries_ChangeRequestId_Id",
                table: "AuditEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AuditEntries_BundleHash",
                table: "AuditEntries");

            migrationBuilder.DropColumn(
                name: "BundleHash",
                table: "AuditEntries");

            migrationBuilder.DropColumn(
                name: "ChangeRequestId",
                table: "AuditEntries");

            migrationBuilder.DropColumn(
                name: "ChangeRequestVersion",
                table: "AuditEntries");
        }
    }
}
