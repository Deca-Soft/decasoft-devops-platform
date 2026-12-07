using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChangeRequestServices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ChangeRequests_RequesterUserId",
                table: "ChangeRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ChangeRequests_Status",
                table: "ChangeRequests");

            migrationBuilder.AddColumn<int>(
                name: "FirstApproverUserId",
                table: "ChangeRequests",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Origin",
                table: "ChangeRequests",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Form");

            migrationBuilder.AddColumn<bool>(
                name: "ProductionRuleApplied",
                table: "ChangeRequestDecisions",
                type: "bit",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ChangeRequests_FirstApproverUserId",
                table: "ChangeRequests",
                column: "FirstApproverUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ChangeRequests_RequesterUserId_Id",
                table: "ChangeRequests",
                columns: new[] { "RequesterUserId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_ChangeRequests_Status_Id",
                table: "ChangeRequests",
                columns: new[] { "Status", "Id" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_ChangeRequests_FirstApproverIsNotRequester",
                table: "ChangeRequests",
                sql: "[FirstApproverUserId] <> [RequesterUserId]");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ChangeRequests_FirstApproverOnlyWhileSubmitted",
                table: "ChangeRequests",
                sql: "[FirstApproverUserId] IS NULL OR [Status] = N'Submitted'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ChangeRequests_Origin",
                table: "ChangeRequests",
                sql: "[Origin] COLLATE Latin1_General_100_BIN2 IN (N'Form')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ChangeRequests_Status",
                table: "ChangeRequests",
                sql: "[Status] COLLATE Latin1_General_100_BIN2 IN (N'Draft', N'Submitted', N'Approved', N'Rejected', N'Cancelled', N'Run', N'Verified', N'Failed')");

            migrationBuilder.CreateIndex(
                name: "UX_ChangeRequestDecisions_ChangeRequestId_VersionNumber_ApproverUserId",
                table: "ChangeRequestDecisions",
                columns: new[] { "ChangeRequestId", "VersionNumber", "ApproverUserId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_ChangeRequests_Users_FirstApproverUserId",
                table: "ChangeRequests",
                column: "FirstApproverUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ChangeRequests_Users_FirstApproverUserId",
                table: "ChangeRequests");

            migrationBuilder.DropIndex(
                name: "IX_ChangeRequests_FirstApproverUserId",
                table: "ChangeRequests");

            migrationBuilder.DropIndex(
                name: "IX_ChangeRequests_RequesterUserId_Id",
                table: "ChangeRequests");

            migrationBuilder.DropIndex(
                name: "IX_ChangeRequests_Status_Id",
                table: "ChangeRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ChangeRequests_FirstApproverIsNotRequester",
                table: "ChangeRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ChangeRequests_FirstApproverOnlyWhileSubmitted",
                table: "ChangeRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ChangeRequests_Origin",
                table: "ChangeRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ChangeRequests_Status",
                table: "ChangeRequests");

            migrationBuilder.DropIndex(
                name: "UX_ChangeRequestDecisions_ChangeRequestId_VersionNumber_ApproverUserId",
                table: "ChangeRequestDecisions");

            migrationBuilder.DropColumn(
                name: "FirstApproverUserId",
                table: "ChangeRequests");

            migrationBuilder.DropColumn(
                name: "Origin",
                table: "ChangeRequests");

            migrationBuilder.DropColumn(
                name: "ProductionRuleApplied",
                table: "ChangeRequestDecisions");

            migrationBuilder.CreateIndex(
                name: "IX_ChangeRequests_RequesterUserId",
                table: "ChangeRequests",
                column: "RequesterUserId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ChangeRequests_Status",
                table: "ChangeRequests",
                sql: "[Status] COLLATE Latin1_General_100_BIN2 IN (N'Draft', N'Submitted', N'Approved', N'Rejected', N'Cancelled', N'Run', N'Verified')");
        }
    }
}
