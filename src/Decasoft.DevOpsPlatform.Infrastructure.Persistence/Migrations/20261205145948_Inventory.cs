using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Inventory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InventoryItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ResourceId = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false),
                    ResourceIdHash = table.Column<byte[]>(type: "binary(32)", fixedLength: true, maxLength: 32, nullable: false),
                    SubscriptionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ResourceGroup = table.Column<string>(type: "nvarchar(90)", maxLength: 90, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: false),
                    Type = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Location = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    TagsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    FirstSeenAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastSeenAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastScanId = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryItems", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InventoryScans",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SubscriptionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ResourceGroup = table.Column<string>(type: "nvarchar(90)", maxLength: 90, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    StartedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    FinishedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ItemsSeen = table.Column<int>(type: "int", nullable: false),
                    ItemsRemoved = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryScans", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryItems_LastSeenAtUtc_Id",
                table: "InventoryItems",
                columns: new[] { "LastSeenAtUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryItems_Name_Id",
                table: "InventoryItems",
                columns: new[] { "Name", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryItems_ResourceGroup_Id",
                table: "InventoryItems",
                columns: new[] { "ResourceGroup", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryItems_ResourceGroup_Name_Id",
                table: "InventoryItems",
                columns: new[] { "ResourceGroup", "Name", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryItems_SubscriptionId_ResourceGroup_LastScanId",
                table: "InventoryItems",
                columns: new[] { "SubscriptionId", "ResourceGroup", "LastScanId" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryItems_Type_Id",
                table: "InventoryItems",
                columns: new[] { "Type", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryItems_Type_Name_Id",
                table: "InventoryItems",
                columns: new[] { "Type", "Name", "Id" });

            migrationBuilder.CreateIndex(
                name: "UX_InventoryItems_ResourceIdHash",
                table: "InventoryItems",
                column: "ResourceIdHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryScans_StartedAtUtc_Id",
                table: "InventoryScans",
                columns: new[] { "StartedAtUtc", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InventoryItems");

            migrationBuilder.DropTable(
                name: "InventoryScans");
        }
    }
}
