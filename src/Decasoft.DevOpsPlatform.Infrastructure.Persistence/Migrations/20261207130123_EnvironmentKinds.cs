using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EnvironmentKinds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Existing environments become Prod and production: fail closed until an Admin sets each one (docs/23 §5).
            migrationBuilder.AddColumn<bool>(
                name: "IsProduction",
                table: "Environments",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "Environments",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Prod");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Environments_Kind",
                table: "Environments",
                sql: "[Kind] COLLATE Latin1_General_100_BIN2 IN (N'Dev', N'Test', N'Prod', N'Other')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Environments_ProdIsProduction",
                table: "Environments",
                sql: "[Kind] COLLATE Latin1_General_100_BIN2 <> N'Prod' OR [IsProduction] = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Environments_Kind",
                table: "Environments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Environments_ProdIsProduction",
                table: "Environments");

            migrationBuilder.DropColumn(
                name: "IsProduction",
                table: "Environments");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "Environments");
        }
    }
}
