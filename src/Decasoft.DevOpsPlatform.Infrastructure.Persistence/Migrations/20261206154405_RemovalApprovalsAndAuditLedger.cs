using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RemovalApprovalsAndAuditLedger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The same table EF would create, as an append-only ledger: EF has no ledger API (docs/20 §1). A ledger table
            // can't be converted later, and later changes may only add nullable columns.
            migrationBuilder.Sql("""
                CREATE TABLE [AuditEntries] (
                    [Id] int NOT NULL IDENTITY(1, 1),
                    [CreationKey] uniqueidentifier NOT NULL,
                    [Action] nvarchar(64) NOT NULL,
                    [ActorUserId] int NULL,
                    [OccurredAtUtc] datetimeoffset NOT NULL,
                    [InventoryRemovalRefusalId] int NULL,
                    [RemovalGuard] nvarchar(32) NULL,
                    [SubscriptionId] uniqueidentifier NULL,
                    [ResourceGroup] nvarchar(90) NULL,
                    [Total] int NULL,
                    [Removing] int NULL,
                    [RemovalHash] binary(32) NULL,
                    [RemovedGroups] nvarchar(max) NULL,
                    [InventoryRunId] int NULL,
                    CONSTRAINT [PK_AuditEntries] PRIMARY KEY ([Id]),
                    CONSTRAINT [FK_AuditEntries_Users_ActorUserId] FOREIGN KEY ([ActorUserId]) REFERENCES [Users] ([Id])
                )
                WITH (LEDGER = ON (APPEND_ONLY = ON));
                """);

            migrationBuilder.CreateTable(
                name: "InventoryRemovalRefusals",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CreationKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Guard = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    SubscriptionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ResourceGroup = table.Column<string>(type: "nvarchar(90)", maxLength: 90, nullable: true),
                    Total = table.Column<int>(type: "int", nullable: false),
                    Removing = table.Column<int>(type: "int", nullable: false),
                    RemovalHash = table.Column<byte[]>(type: "binary(32)", fixedLength: true, maxLength: 32, nullable: true),
                    RemovedGroups = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    RefusedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RefusedInRunId = table.Column<int>(type: "int", nullable: true),
                    ApprovedByUserId = table.Column<int>(type: "int", nullable: true),
                    ApprovalKey = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ApprovedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ApprovalExpiresAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LatestRunIdAtApproval = table.Column<int>(type: "int", nullable: true),
                    ClosedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UsedInRunId = table.Column<int>(type: "int", nullable: true),
                    Version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryRemovalRefusals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InventoryRemovalRefusals_Users_ApprovedByUserId",
                        column: x => x.ApprovedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntries_ActorUserId",
                table: "AuditEntries",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntries_OccurredAtUtc_Id",
                table: "AuditEntries",
                columns: new[] { "OccurredAtUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "UX_AuditEntries_CreationKey",
                table: "AuditEntries",
                column: "CreationKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryRemovalRefusals_ApprovedByUserId",
                table: "InventoryRemovalRefusals",
                column: "ApprovedByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_InventoryRemovalRefusals_CreationKey",
                table: "InventoryRemovalRefusals",
                column: "CreationKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_InventoryRemovalRefusals_Target",
                table: "InventoryRemovalRefusals",
                columns: new[] { "Guard", "SubscriptionId", "ResourceGroup" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuditEntries");

            migrationBuilder.DropTable(
                name: "InventoryRemovalRefusals");
        }
    }
}
