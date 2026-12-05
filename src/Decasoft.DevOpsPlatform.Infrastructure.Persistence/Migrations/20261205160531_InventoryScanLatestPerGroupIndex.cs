using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InventoryScanLatestPerGroupIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_InventoryScans_SubscriptionId_ResourceGroup_Id",
                table: "InventoryScans",
                columns: new[] { "SubscriptionId", "ResourceGroup", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_InventoryScans_SubscriptionId_ResourceGroup_Id",
                table: "InventoryScans");
        }
    }
}
