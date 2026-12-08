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
                type: "nvarchar(64)",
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
                type: "nvarchar(96)",
                maxLength: 96,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ToolUseId",
                table: "AuditEntries",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            // A SQL script runs the whole migration as one batch, which is compiled before the columns above exist; EXEC compiles
            // each statement only when it runs (DOP-150).
            migrationBuilder.Sql(
                "EXEC(N'CREATE UNIQUE INDEX [UX_AuditEntries_ConversationId_ToolUseId_Action_AgentTurnAttempt] ON [AuditEntries] "
                + "([ConversationId], [ToolUseId], [Action], [AgentTurnAttempt]) WHERE [ToolUseId] IS NOT NULL');");

            migrationBuilder.Sql(
                "EXEC(N'ALTER TABLE [AuditEntries] ADD CONSTRAINT [CK_AuditEntries_ToolUseKey] "
                + "CHECK ([ToolUseId] IS NULL OR ([ConversationId] IS NOT NULL AND [AgentTurnAttempt] IS NOT NULL))');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_AuditEntries_ConversationId_ToolUseId_Action_AgentTurnAttempt",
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
