using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AgentChatDrafts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // sqlcmd without -I turns it off, and the scripts run that way (DOP-150).
            migrationBuilder.Sql("SET QUOTED_IDENTIFIER ON;");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ChangeRequests_Origin",
                table: "ChangeRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ChangeRequestParameters_Provenance",
                table: "ChangeRequestParameters");

            migrationBuilder.AddColumn<string>(
                name: "DraftJson",
                table: "Conversations",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DraftVersion",
                table: "Conversations",
                type: "int",
                nullable: false,
                defaultValue: 0);

            // A script compiles the migration as one batch, before the columns above exist: the check names them, so it runs later.
            migrationBuilder.Sql(
                "EXEC(N'ALTER TABLE [Conversations] ADD CONSTRAINT [CK_Conversations_Draft] CHECK (([DraftVersion] = 0 AND [DraftJson] IS NULL) OR ([DraftVersion] > 0 AND [DraftJson] IS NOT NULL))');");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ChangeRequests_Origin",
                table: "ChangeRequests",
                sql: "[Origin] COLLATE Latin1_General_100_BIN2 IN (N'Form', N'Assistant')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ChangeRequestParameters_Provenance",
                table: "ChangeRequestParameters",
                sql: "[Provenance] COLLATE Latin1_General_100_BIN2 IN (N'Person', N'Assistant', N'BlueprintDefault')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Conversations_Draft",
                table: "Conversations");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ChangeRequests_Origin",
                table: "ChangeRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ChangeRequestParameters_Provenance",
                table: "ChangeRequestParameters");

            migrationBuilder.DropColumn(
                name: "DraftJson",
                table: "Conversations");

            migrationBuilder.DropColumn(
                name: "DraftVersion",
                table: "Conversations");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ChangeRequests_Origin",
                table: "ChangeRequests",
                sql: "[Origin] COLLATE Latin1_General_100_BIN2 IN (N'Form')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ChangeRequestParameters_Provenance",
                table: "ChangeRequestParameters",
                sql: "[Provenance] COLLATE Latin1_General_100_BIN2 IN (N'Person')");
        }
    }
}
