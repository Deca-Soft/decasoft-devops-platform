using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PlatformRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // sqlcmd without -I turns it off, and the scripts run that way (DOP-150).
            migrationBuilder.Sql("SET QUOTED_IDENTIFIER ON;");

            migrationBuilder.AddColumn<int>(
                name: "Kind",
                table: "ChangeRequestRuns",
                type: "int",
                nullable: true);

            // A SQL script runs the whole migration as one batch, which is compiled before the column above exists; EXEC compiles
            // each statement only when it runs (DOP-150). Every run marked before DOP-170 was marked by hand.
            migrationBuilder.Sql("EXEC(N'UPDATE [ChangeRequestRuns] SET [Kind] = 1 WHERE [MarkedAtUtc] IS NOT NULL');");
            migrationBuilder.Sql(
                "EXEC(N'ALTER TABLE [ChangeRequestRuns] ADD CONSTRAINT [CK_ChangeRequestRuns_Kind] CHECK (([MarkedAtUtc] IS NULL AND [Kind] IS NULL) OR ([MarkedAtUtc] IS NOT NULL AND [Kind] IN (1, 2)))');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ChangeRequestRuns_Kind",
                table: "ChangeRequestRuns");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "ChangeRequestRuns");
        }
    }
}
