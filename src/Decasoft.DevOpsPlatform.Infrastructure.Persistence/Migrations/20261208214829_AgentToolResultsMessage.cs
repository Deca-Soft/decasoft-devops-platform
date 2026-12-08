using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AgentToolResultsMessage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET QUOTED_IDENTIFIER ON;");

            migrationBuilder.AddColumn<int>(
                name: "ForAssistantSequence",
                table: "ConversationMessages",
                type: "int",
                nullable: true);

            // Through EXEC: a SQL script compiles the whole migration as one batch, before the new column exists (DOP-150).
            migrationBuilder.Sql(Exec(
                "CREATE UNIQUE INDEX [UX_ConversationMessages_ConversationId_ForAssistantSequence] ON [ConversationMessages] ([ConversationId], [ForAssistantSequence]) "
                + "WHERE [ForAssistantSequence] IS NOT NULL"));
            migrationBuilder.Sql(Exec(
                "ALTER TABLE [ConversationMessages] ADD CONSTRAINT [CK_ConversationMessages_ForAssistantSequence] "
                + "CHECK ([ForAssistantSequence] IS NULL OR ([Origin] = N'ToolResults' AND [ForAssistantSequence] > 0))"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET QUOTED_IDENTIFIER ON;");

            migrationBuilder.DropIndex(
                name: "UX_ConversationMessages_ConversationId_ForAssistantSequence",
                table: "ConversationMessages");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ConversationMessages_ForAssistantSequence",
                table: "ConversationMessages");

            migrationBuilder.DropColumn(
                name: "ForAssistantSequence",
                table: "ConversationMessages");
        }

        private static string Exec(string statement) => $"EXEC(N'{statement.Replace("'", "''", StringComparison.Ordinal)}');";
    }
}
