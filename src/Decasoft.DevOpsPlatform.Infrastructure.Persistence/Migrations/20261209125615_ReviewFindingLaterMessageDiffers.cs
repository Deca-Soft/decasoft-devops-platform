using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReviewFindingLaterMessageDiffers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ReviewFindings_Code",
                table: "ReviewFindings");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ReviewFindings_Code",
                table: "ReviewFindings",
                sql: "[Code] COLLATE Latin1_General_100_BIN2 IN (N'target_not_named', N'parameter_not_from_requester', N'value_from_azure_text', N'change_larger_than_asked', N'production_environment', N'production_target', N'security_sensitive_field', N'later_message_differs')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ReviewFindings_Code",
                table: "ReviewFindings");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ReviewFindings_Code",
                table: "ReviewFindings",
                sql: "[Code] COLLATE Latin1_General_100_BIN2 IN (N'target_not_named', N'parameter_not_from_requester', N'value_from_azure_text', N'change_larger_than_asked', N'production_environment', N'production_target', N'security_sensitive_field')");
        }
    }
}
