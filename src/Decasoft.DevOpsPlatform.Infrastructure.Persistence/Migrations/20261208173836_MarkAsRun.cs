using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MarkAsRun : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "LatestVersionRuns",
                table: "ChangeRequests",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "ChangeRequestRuns",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ChangeRequestId = table.Column<int>(type: "int", nullable: false),
                    CreationKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VersionNumber = table.Column<int>(type: "int", nullable: false),
                    BundleHash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    Attempt = table.Column<int>(type: "int", nullable: false),
                    MarkedByUserId = table.Column<int>(type: "int", nullable: false),
                    MarkedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChangeRequestRuns", x => x.Id);
                    table.CheckConstraint("CK_ChangeRequestRuns_Attempt", "[Attempt] BETWEEN 1 AND 20");
                    table.CheckConstraint("CK_ChangeRequestRuns_BundleHash", "[BundleHash] NOT LIKE '%[^0-9a-f]%' COLLATE Latin1_General_100_BIN2");
                    table.ForeignKey(
                        name: "FK_ChangeRequestRuns_ChangeRequestVersions_ChangeRequestId_VersionNumber_BundleHash",
                        columns: x => new { x.ChangeRequestId, x.VersionNumber, x.BundleHash },
                        principalTable: "ChangeRequestVersions",
                        principalColumns: new[] { "ChangeRequestId", "Number", "BundleHash" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ChangeRequestRuns_ChangeRequests_ChangeRequestId",
                        column: x => x.ChangeRequestId,
                        principalTable: "ChangeRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ChangeRequestRuns_Users_MarkedByUserId",
                        column: x => x.MarkedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ChangeRequests_EnvironmentId_StackKey_Id",
                table: "ChangeRequests",
                columns: new[] { "EnvironmentId", "StackKey", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_ChangeRequestRuns_ChangeRequestId_VersionNumber_BundleHash",
                table: "ChangeRequestRuns",
                columns: new[] { "ChangeRequestId", "VersionNumber", "BundleHash" });

            migrationBuilder.CreateIndex(
                name: "IX_ChangeRequestRuns_MarkedByUserId",
                table: "ChangeRequestRuns",
                column: "MarkedByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_ChangeRequestRuns_ChangeRequestId_VersionNumber_Attempt",
                table: "ChangeRequestRuns",
                columns: new[] { "ChangeRequestId", "VersionNumber", "Attempt" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_ChangeRequestRuns_CreationKey",
                table: "ChangeRequestRuns",
                column: "CreationKey",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ChangeRequestRuns");

            migrationBuilder.DropIndex(
                name: "IX_ChangeRequests_EnvironmentId_StackKey_Id",
                table: "ChangeRequests");

            migrationBuilder.DropColumn(
                name: "LatestVersionRuns",
                table: "ChangeRequests");
        }
    }
}
