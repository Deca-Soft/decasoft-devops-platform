using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PreviewRunsOpenIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PreviewRuns_Queued",
                table: "PreviewRuns");

            migrationBuilder.CreateIndex(
                name: "IX_PreviewRuns_Open",
                table: "PreviewRuns",
                column: "Id",
                filter: "[Status] IN (N'Queued', N'Running')")
                .Annotation("SqlServer:Include", new[] { "Status", "ExpiresAtUtc", "RequestedByUserId" });

            migrationBuilder.CreateIndex(
                name: "UX_PreviewRuns_OpenPerVersion",
                table: "PreviewRuns",
                columns: new[] { "ChangeRequestId", "VersionNumber" },
                unique: true,
                filter: "[Status] IN (N'Queued', N'Running')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_PreviewRuns_OpenPerVersion",
                table: "PreviewRuns");

            migrationBuilder.DropIndex(
                name: "IX_PreviewRuns_Open",
                table: "PreviewRuns");

            migrationBuilder.CreateIndex(
                name: "IX_PreviewRuns_Queued",
                table: "PreviewRuns",
                column: "Id",
                filter: "[Status] = N'Queued'")
                .Annotation("SqlServer:Include", new[] { "ExpiresAtUtc" });
        }
    }
}
