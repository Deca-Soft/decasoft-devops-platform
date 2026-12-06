using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InventoryScanFilteredIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_InventoryScans_NotCompleted",
                table: "InventoryScans",
                columns: new[] { "SubscriptionId", "ResourceGroup", "Id" },
                filter: "[Status] <> N'Completed'")
                .Annotation("SqlServer:Include", new[] { "Status", "Kind", "StartedAtUtc", "FinishedAtUtc", "ItemsSeen", "ItemsRemoved", "FailureCode" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryScans_RemovalsWithRows",
                table: "InventoryScans",
                column: "Id",
                filter: "[Kind] = N'Removal' AND [ItemsRemoved] > 0")
                .Annotation("SqlServer:Include", new[] { "StartedAtUtc", "SubscriptionId", "ResourceGroup" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_InventoryScans_NotCompleted",
                table: "InventoryScans");

            migrationBuilder.DropIndex(
                name: "IX_InventoryScans_RemovalsWithRows",
                table: "InventoryScans");
        }
    }
}
