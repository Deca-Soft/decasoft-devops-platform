using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SharedGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_Environments_SubscriptionId_ResourceGroupKey",
                table: "Environments");

            migrationBuilder.CreateIndex(
                name: "IX_Environments_SubscriptionId_ResourceGroupKey",
                table: "Environments",
                columns: new[] { "SubscriptionId", "ResourceGroupKey" });

            migrationBuilder.CreateIndex(
                name: "UX_Environments_ProjectId_SubscriptionId_ResourceGroupKey",
                table: "Environments",
                columns: new[] { "ProjectId", "SubscriptionId", "ResourceGroupKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Environments_SubscriptionId_ResourceGroupKey",
                table: "Environments");

            migrationBuilder.DropIndex(
                name: "UX_Environments_ProjectId_SubscriptionId_ResourceGroupKey",
                table: "Environments");

            migrationBuilder.CreateIndex(
                name: "UX_Environments_SubscriptionId_ResourceGroupKey",
                table: "Environments",
                columns: new[] { "SubscriptionId", "ResourceGroupKey" },
                unique: true);
        }
    }
}
