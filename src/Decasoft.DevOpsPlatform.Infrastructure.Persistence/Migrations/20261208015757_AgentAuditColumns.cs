using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AgentAuditColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte>(
                name: "AgentTurnAttempt",
                table: "AuditEntries",
                type: "tinyint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AgentTurnId",
                table: "AuditEntries",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "ArgumentsSha256",
                table: "AuditEntries",
                type: "binary(32)",
                fixedLength: true,
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ConversationId",
                table: "AuditEntries",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OutcomeCode",
                table: "AuditEntries",
                type: "varchar(64)",
                unicode: false,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "ResultSha256",
                table: "AuditEntries",
                type: "binary(32)",
                fixedLength: true,
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ToolName",
                table: "AuditEntries",
                type: "varchar(96)",
                unicode: false,
                maxLength: 96,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ToolUseId",
                table: "AuditEntries",
                type: "varchar(64)",
                unicode: false,
                maxLength: 64,
                nullable: true,
                collation: "Latin1_General_100_BIN2");

            // A SQL script runs the whole migration as one batch, which is compiled before the columns above exist; EXEC compiles
            // each statement only when it runs (DOP-150).
            migrationBuilder.Sql(
                "EXEC(N'CREATE UNIQUE INDEX [UX_AuditEntries_ConversationId_ToolUseId_Action_AgentTurnAttempt] ON [AuditEntries] "
                + "([ConversationId], [ToolUseId], [Action], [AgentTurnAttempt]) WHERE [ToolUseId] IS NOT NULL');");

            migrationBuilder.Sql(
                "EXEC(N'ALTER TABLE [AuditEntries] ADD CONSTRAINT [CK_AuditEntries_OutcomeCode] "
                + "CHECK ([OutcomeCode] NOT LIKE ''%[^a-z0-9._]%'' COLLATE Latin1_General_100_BIN2)');");

            migrationBuilder.Sql(
                "EXEC(N'ALTER TABLE [AuditEntries] ADD CONSTRAINT [CK_AuditEntries_ToolName] "
                + "CHECK ([ToolName] <> '''' AND [ToolName] NOT LIKE ''%[^A-Za-z0-9_-]%'' COLLATE Latin1_General_100_BIN2)');");

            migrationBuilder.Sql(
                "EXEC(N'ALTER TABLE [AuditEntries] ADD CONSTRAINT [CK_AuditEntries_ToolUseId] "
                + "CHECK ([ToolUseId] <> '''' AND [ToolUseId] NOT LIKE ''%[^A-Za-z0-9_-]%'' COLLATE Latin1_General_100_BIN2)');");

            migrationBuilder.Sql(
                "EXEC(N'ALTER TABLE [AuditEntries] ADD CONSTRAINT [CK_AuditEntries_ToolUseKey] "
                + "CHECK ([ToolUseId] IS NULL OR ([ConversationId] IS NOT NULL AND [AgentTurnAttempt] IS NOT NULL))');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // On a ledger DROP COLUMN only hides a column and Up then adds empty ones, so a tool call already recorded could be
            // recorded again (invariant 7): refuse while any agent column holds a value. EXEC, because an idempotent script compiles
            // this on databases that never had the columns.
            migrationBuilder.Sql(
                "EXEC(N'IF EXISTS (SELECT 1 FROM [AuditEntries] WHERE [ConversationId] IS NOT NULL OR [AgentTurnId] IS NOT NULL "
                + "OR [AgentTurnAttempt] IS NOT NULL OR [ToolUseId] IS NOT NULL OR [ToolName] IS NOT NULL OR [ArgumentsSha256] IS NOT NULL "
                + "OR [ResultSha256] IS NOT NULL OR [OutcomeCode] IS NOT NULL) "
                + "THROW 50000, N''AgentAuditColumns cannot be reverted while AuditEntries holds agent entries.'', 1;');");

            migrationBuilder.DropIndex(
                name: "UX_AuditEntries_ConversationId_ToolUseId_Action_AgentTurnAttempt",
                table: "AuditEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AuditEntries_OutcomeCode",
                table: "AuditEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AuditEntries_ToolName",
                table: "AuditEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AuditEntries_ToolUseId",
                table: "AuditEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AuditEntries_ToolUseKey",
                table: "AuditEntries");

            migrationBuilder.DropColumn(
                name: "AgentTurnAttempt",
                table: "AuditEntries");

            migrationBuilder.DropColumn(
                name: "AgentTurnId",
                table: "AuditEntries");

            migrationBuilder.DropColumn(
                name: "ArgumentsSha256",
                table: "AuditEntries");

            migrationBuilder.DropColumn(
                name: "ConversationId",
                table: "AuditEntries");

            migrationBuilder.DropColumn(
                name: "OutcomeCode",
                table: "AuditEntries");

            migrationBuilder.DropColumn(
                name: "ResultSha256",
                table: "AuditEntries");

            migrationBuilder.DropColumn(
                name: "ToolName",
                table: "AuditEntries");

            migrationBuilder.DropColumn(
                name: "ToolUseId",
                table: "AuditEntries");
        }
    }
}
