using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InventoryRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "InventoryRunId",
                table: "InventoryScans",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "InventoryRuns",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CreationKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StartedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    FinishedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryRuns", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryScans_InventoryRunId",
                table: "InventoryScans",
                column: "InventoryRunId");

            migrationBuilder.CreateIndex(
                name: "UX_InventoryRuns_CreationKey",
                table: "InventoryRuns",
                column: "CreationKey",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_InventoryScans_InventoryRuns_InventoryRunId",
                table: "InventoryScans",
                column: "InventoryRunId",
                principalTable: "InventoryRuns",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_InventoryScans_InventoryRuns_InventoryRunId",
                table: "InventoryScans");

            migrationBuilder.DropTable(
                name: "InventoryRuns");

            migrationBuilder.DropIndex(
                name: "IX_InventoryScans_InventoryRunId",
                table: "InventoryScans");

            migrationBuilder.DropColumn(
                name: "InventoryRunId",
                table: "InventoryScans");
        }
    }
}
