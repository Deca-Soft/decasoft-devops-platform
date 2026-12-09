using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReviewAuditColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ReviewChainId",
                table: "AuditEntries",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReviewFindingId",
                table: "AuditEntries",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReviewOutcome",
                table: "AuditEntries",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "ReviewStep",
                table: "AuditEntries",
                type: "tinyint",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // A ledger only hides a dropped column, so a later Up would add empty ones beside a recorded review step.
            migrationBuilder.Sql(Exec(
                "IF EXISTS (SELECT 1 FROM [AuditEntries] WHERE [ReviewChainId] IS NOT NULL OR [ReviewStep] IS NOT NULL OR [ReviewFindingId] IS NOT NULL OR [ReviewOutcome] IS NOT NULL) "
                + "THROW 50000, N'ReviewAuditColumns cannot be reverted while AuditEntries holds a review step.', 1;"));

            migrationBuilder.DropColumn(
                name: "ReviewChainId",
                table: "AuditEntries");

            migrationBuilder.DropColumn(
                name: "ReviewFindingId",
                table: "AuditEntries");

            migrationBuilder.DropColumn(
                name: "ReviewOutcome",
                table: "AuditEntries");

            migrationBuilder.DropColumn(
                name: "ReviewStep",
                table: "AuditEntries");
        }

        private static string Exec(string statement) => $"EXEC(N'{statement.Replace("'", "''", StringComparison.Ordinal)}');";
    }
}
