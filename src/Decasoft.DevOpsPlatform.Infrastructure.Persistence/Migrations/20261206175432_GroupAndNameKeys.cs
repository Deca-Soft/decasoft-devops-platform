using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GroupAndNameKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_InventoryScans_NotCompleted",
                table: "InventoryScans");

            migrationBuilder.DropIndex(
                name: "IX_InventoryScans_RemovalsWithRows",
                table: "InventoryScans");

            migrationBuilder.DropIndex(
                name: "IX_InventoryScans_SubscriptionId_ResourceGroup_Id",
                table: "InventoryScans");

            migrationBuilder.DropIndex(
                name: "UX_InventoryRemovalRefusals_Target",
                table: "InventoryRemovalRefusals");

            migrationBuilder.DropIndex(
                name: "IX_InventoryItems_ResourceGroup_Name_Id",
                table: "InventoryItems");

            migrationBuilder.DropIndex(
                name: "IX_InventoryItems_SubscriptionId_ResourceGroup_LastScanId",
                table: "InventoryItems");

            migrationBuilder.DropIndex(
                name: "UX_Environments_SubscriptionId_ResourceGroup",
                table: "Environments");

            migrationBuilder.AddColumn<string>(
                name: "NameKey",
                table: "Projects",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "",
                collation: "Latin1_General_100_BIN2");

            migrationBuilder.AddColumn<string>(
                name: "ResourceGroupKey",
                table: "InventoryScans",
                type: "nvarchar(90)",
                maxLength: 90,
                nullable: false,
                defaultValue: "",
                collation: "Latin1_General_100_BIN2");

            migrationBuilder.AddColumn<string>(
                name: "ResourceGroupKey",
                table: "InventoryRemovalRefusals",
                type: "nvarchar(90)",
                maxLength: 90,
                nullable: true,
                collation: "Latin1_General_100_BIN2");

            migrationBuilder.AddColumn<string>(
                name: "ResourceGroupKey",
                table: "InventoryItems",
                type: "nvarchar(90)",
                maxLength: 90,
                nullable: false,
                defaultValue: "",
                collation: "Latin1_General_100_BIN2");

            migrationBuilder.AddColumn<string>(
                name: "ResourceGroupKey",
                table: "Environments",
                type: "nvarchar(90)",
                maxLength: 90,
                nullable: false,
                defaultValue: "",
                collation: "Latin1_General_100_BIN2");

            // The rows written before the keys existed; new rows get theirs from C# (ToUpperInvariant). UPPER under a version 100
            // collation uses Unicode 5.0 case data, so a name with a character whose casing changed since keeps a key C# would
            // not give it.
            migrationBuilder.Sql("UPDATE [Projects] SET [NameKey] = UPPER([Name] COLLATE Latin1_General_100_BIN2);");
            migrationBuilder.Sql("UPDATE [Environments] SET [ResourceGroupKey] = UPPER([ResourceGroup] COLLATE Latin1_General_100_BIN2);");
            migrationBuilder.Sql("UPDATE [InventoryItems] SET [ResourceGroupKey] = UPPER([ResourceGroup] COLLATE Latin1_General_100_BIN2);");
            migrationBuilder.Sql("UPDATE [InventoryScans] SET [ResourceGroupKey] = UPPER([ResourceGroup] COLLATE Latin1_General_100_BIN2);");
            migrationBuilder.Sql("UPDATE [InventoryRemovalRefusals] SET [ResourceGroupKey] = UPPER([ResourceGroup] COLLATE Latin1_General_100_BIN2) WHERE [ResourceGroup] IS NOT NULL;");

            migrationBuilder.CreateIndex(
                name: "UX_Projects_NameKey",
                table: "Projects",
                column: "NameKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryScans_NotCompleted",
                table: "InventoryScans",
                columns: new[] { "SubscriptionId", "ResourceGroupKey", "Id" },
                filter: "[Status] <> N'Completed'")
                .Annotation("SqlServer:Include", new[] { "ResourceGroup", "Status", "Kind", "StartedAtUtc", "FinishedAtUtc", "ItemsSeen", "ItemsRemoved", "FailureCode" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryScans_RemovalsWithRows",
                table: "InventoryScans",
                column: "Id",
                filter: "[Kind] = N'Removal' AND [ItemsRemoved] > 0")
                .Annotation("SqlServer:Include", new[] { "StartedAtUtc", "SubscriptionId", "ResourceGroup", "ResourceGroupKey" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryScans_SubscriptionId_ResourceGroupKey_Id",
                table: "InventoryScans",
                columns: new[] { "SubscriptionId", "ResourceGroupKey", "Id" });

            migrationBuilder.CreateIndex(
                name: "UX_InventoryRemovalRefusals_Target",
                table: "InventoryRemovalRefusals",
                columns: new[] { "Guard", "SubscriptionId", "ResourceGroupKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryItems_ResourceGroupKey_Name_Id",
                table: "InventoryItems",
                columns: new[] { "ResourceGroupKey", "Name", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryItems_SubscriptionId_ResourceGroupKey_LastScanId",
                table: "InventoryItems",
                columns: new[] { "SubscriptionId", "ResourceGroupKey", "LastScanId" });

            migrationBuilder.CreateIndex(
                name: "UX_Environments_SubscriptionId_ResourceGroupKey",
                table: "Environments",
                columns: new[] { "SubscriptionId", "ResourceGroupKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_Projects_NameKey",
                table: "Projects");

            migrationBuilder.DropIndex(
                name: "IX_InventoryScans_NotCompleted",
                table: "InventoryScans");

            migrationBuilder.DropIndex(
                name: "IX_InventoryScans_RemovalsWithRows",
                table: "InventoryScans");

            migrationBuilder.DropIndex(
                name: "IX_InventoryScans_SubscriptionId_ResourceGroupKey_Id",
                table: "InventoryScans");

            migrationBuilder.DropIndex(
                name: "UX_InventoryRemovalRefusals_Target",
                table: "InventoryRemovalRefusals");

            migrationBuilder.DropIndex(
                name: "IX_InventoryItems_ResourceGroupKey_Name_Id",
                table: "InventoryItems");

            migrationBuilder.DropIndex(
                name: "IX_InventoryItems_SubscriptionId_ResourceGroupKey_LastScanId",
                table: "InventoryItems");

            migrationBuilder.DropIndex(
                name: "UX_Environments_SubscriptionId_ResourceGroupKey",
                table: "Environments");

            migrationBuilder.DropColumn(
                name: "NameKey",
                table: "Projects");

            migrationBuilder.DropColumn(
                name: "ResourceGroupKey",
                table: "InventoryScans");

            migrationBuilder.DropColumn(
                name: "ResourceGroupKey",
                table: "InventoryRemovalRefusals");

            migrationBuilder.DropColumn(
                name: "ResourceGroupKey",
                table: "InventoryItems");

            migrationBuilder.DropColumn(
                name: "ResourceGroupKey",
                table: "Environments");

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

            migrationBuilder.CreateIndex(
                name: "IX_InventoryScans_SubscriptionId_ResourceGroup_Id",
                table: "InventoryScans",
                columns: new[] { "SubscriptionId", "ResourceGroup", "Id" });

            migrationBuilder.CreateIndex(
                name: "UX_InventoryRemovalRefusals_Target",
                table: "InventoryRemovalRefusals",
                columns: new[] { "Guard", "SubscriptionId", "ResourceGroup" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryItems_ResourceGroup_Name_Id",
                table: "InventoryItems",
                columns: new[] { "ResourceGroup", "Name", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryItems_SubscriptionId_ResourceGroup_LastScanId",
                table: "InventoryItems",
                columns: new[] { "SubscriptionId", "ResourceGroup", "LastScanId" });

            migrationBuilder.CreateIndex(
                name: "UX_Environments_SubscriptionId_ResourceGroup",
                table: "Environments",
                columns: new[] { "SubscriptionId", "ResourceGroup" },
                unique: true);
        }
    }
}
