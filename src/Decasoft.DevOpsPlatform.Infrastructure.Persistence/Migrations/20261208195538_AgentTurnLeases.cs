using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AgentTurnLeases : Migration
    {
        private const string AmountsCheck = "[CacheReadTokens] >= 0 AND [CacheWriteTokens] >= 0 AND [SettledMicroUsd] >= 0";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET QUOTED_IDENTIFIER ON;");

            migrationBuilder.AddColumn<int>(
                name: "SenderRoles",
                table: "AgentTurns",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SenderSessionIssuedAtUtc",
                table: "AgentTurns",
                type: "datetimeoffset",
                nullable: true);

            // Through EXEC: a SQL script compiles the whole migration as one batch, before the new column exists (DOP-150).
            migrationBuilder.Sql(Exec("ALTER TABLE [AgentTurns] ADD CONSTRAINT [CK_AgentTurns_SenderRoles] CHECK ([SenderRoles] BETWEEN 0 AND 31)"));

            // A column a CHECK constraint reads can't change its nullability, so the check goes and comes back around it.
            migrationBuilder.Sql(Exec("ALTER TABLE [AgentModelCalls] DROP CONSTRAINT [CK_AgentModelCalls_Amounts]"));
            migrationBuilder.Sql(Exec("ALTER TABLE [AgentModelCalls] ALTER COLUMN [SettledMicroUsd] bigint NULL"));
            migrationBuilder.Sql(Exec($"ALTER TABLE [AgentModelCalls] ADD CONSTRAINT [CK_AgentModelCalls_Amounts] CHECK ({AmountsCheck})"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET QUOTED_IDENTIFIER ON;");

            // A null is a call not priced; any number put in its place would claim a cost nobody measured.
            migrationBuilder.Sql(Exec(
                "IF EXISTS (SELECT 1 FROM [AgentModelCalls] WHERE [SettledMicroUsd] IS NULL) "
                + "THROW 50000, N'AgentTurnLeases cannot be reverted while a model call has no settled cost.', 1;"));

            migrationBuilder.Sql(Exec("ALTER TABLE [AgentModelCalls] DROP CONSTRAINT [CK_AgentModelCalls_Amounts]"));
            migrationBuilder.Sql(Exec("ALTER TABLE [AgentModelCalls] ALTER COLUMN [SettledMicroUsd] bigint NOT NULL"));
            migrationBuilder.Sql(Exec($"ALTER TABLE [AgentModelCalls] ADD CONSTRAINT [CK_AgentModelCalls_Amounts] CHECK ({AmountsCheck})"));

            migrationBuilder.Sql(Exec("ALTER TABLE [AgentTurns] DROP CONSTRAINT [CK_AgentTurns_SenderRoles]"));

            migrationBuilder.DropColumn(
                name: "SenderRoles",
                table: "AgentTurns");

            migrationBuilder.DropColumn(
                name: "SenderSessionIssuedAtUtc",
                table: "AgentTurns");
        }

        private static string Exec(string statement) => $"EXEC(N'{statement.Replace("'", "''", StringComparison.Ordinal)}');";
    }
}
