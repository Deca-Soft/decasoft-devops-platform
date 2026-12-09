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
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddCheckConstraint(
                name: "CK_ChangeRequestRuns_Kind",
                table: "ChangeRequestRuns",
                sql: "[Kind] IN (1, 2)");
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
