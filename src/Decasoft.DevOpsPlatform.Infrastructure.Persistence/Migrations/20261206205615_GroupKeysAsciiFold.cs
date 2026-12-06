using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GroupKeysAsciiFold : Migration
    {
        // ResourceGroupNames.KeyOf in SQL: only ASCII a-z fold, every other character stays as it is. UPPER, used by the
        // previous migration, also cases letters C# leaves alone (U+0131 to "I"), so a row could share another group's key.
        private const string Key = "TRANSLATE([ResourceGroup] COLLATE Latin1_General_100_BIN2, N'abcdefghijklmnopqrstuvwxyz', N'ABCDEFGHIJKLMNOPQRSTUVWXYZ')";

        private static readonly string[] Tables = ["Environments", "InventoryItems", "InventoryScans", "InventoryRemovalRefusals"];

        /// <summary>The statement that rewrites a table's keys; also run by the SQL tests that compare it with C#.</summary>
        internal static string Backfill(string table) =>
            $"UPDATE [{table}] SET [ResourceGroupKey] = {Key} WHERE [ResourceGroup] IS NOT NULL;";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var table in Tables)
            {
                migrationBuilder.Sql(Backfill(table));
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in Tables)
            {
                migrationBuilder.Sql($"UPDATE [{table}] SET [ResourceGroupKey] = UPPER([ResourceGroup] COLLATE Latin1_General_100_BIN2) WHERE [ResourceGroup] IS NOT NULL;");
            }
        }
    }
}
