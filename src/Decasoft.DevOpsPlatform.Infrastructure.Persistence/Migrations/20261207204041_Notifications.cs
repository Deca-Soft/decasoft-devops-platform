using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Notifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "RolesAtLastSignIn",
                table: "Users",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "Notifications",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RecipientUserId = table.Column<int>(type: "int", nullable: false),
                    Type = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ChangeRequestId = table.Column<int>(type: "int", nullable: false),
                    SourceKind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    SourceId = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ReadAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Notifications", x => x.Id);
                    table.CheckConstraint("CK_Notifications_SourceKind", "[SourceKind] COLLATE Latin1_General_100_BIN2 IN (N'AuditEntry', N'PreviewRun')");
                    table.CheckConstraint("CK_Notifications_Type", "[Type] COLLATE Latin1_General_100_BIN2 IN (N'ApprovalNeeded', N'Approved', N'Rejected', N'SecondApprovalNeeded', N'PreviewSucceeded', N'PreviewFailed', N'CancelledByAdmin')");
                    table.ForeignKey(
                        name: "FK_Notifications_ChangeRequests_ChangeRequestId",
                        column: x => x.ChangeRequestId,
                        principalTable: "ChangeRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Notifications_Users_RecipientUserId",
                        column: x => x.RecipientUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Users_RolesAtLastSignIn",
                table: "Users",
                sql: "[RolesAtLastSignIn] BETWEEN 0 AND 31");

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_ChangeRequestId",
                table: "Notifications",
                column: "ChangeRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_RecipientUserId_Id",
                table: "Notifications",
                columns: new[] { "RecipientUserId", "Id" })
                .Annotation("SqlServer:Include", new[] { "ReadAtUtc", "Type", "ChangeRequestId" });

            migrationBuilder.CreateIndex(
                name: "UX_Notifications_Source_Recipient_Type",
                table: "Notifications",
                columns: new[] { "SourceKind", "SourceId", "RecipientUserId", "Type" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Notifications");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Users_RolesAtLastSignIn",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "RolesAtLastSignIn",
                table: "Users");
        }
    }
}
