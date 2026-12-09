using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RequestsByLastChange : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // sqlcmd without -I turns it off, and the script runs as one session with later writes to filtered indexes.
            migrationBuilder.Sql("SET QUOTED_IDENTIFIER ON;");

            migrationBuilder.CreateIndex(
                name: "IX_ChangeRequests_Status_ModifiedAtUtc_Id",
                table: "ChangeRequests",
                columns: new[] { "Status", "ModifiedAtUtc", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ChangeRequests_Status_ModifiedAtUtc_Id",
                table: "ChangeRequests");
        }
    }
}
