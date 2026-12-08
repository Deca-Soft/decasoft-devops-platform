using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RunAttempts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // sqlcmd without -I turns it off, and the script runs as one session with later writes to filtered indexes.
            migrationBuilder.Sql("SET QUOTED_IDENTIFIER ON;");

            migrationBuilder.AlterColumn<int>(
                name: "MarkedByUserId",
                table: "ChangeRequestRuns",
                type: "int",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "int");

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "MarkedAtUtc",
                table: "ChangeRequestRuns",
                type: "datetimeoffset",
                nullable: true,
                oldClrType: typeof(DateTimeOffset),
                oldType: "datetimeoffset");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ChangeRequestRuns_Marked",
                table: "ChangeRequestRuns",
                sql: "([MarkedByUserId] IS NULL AND [MarkedAtUtc] IS NULL) OR ([MarkedByUserId] IS NOT NULL AND [MarkedAtUtc] IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ChangeRequestRuns_Marked",
                table: "ChangeRequestRuns");

            migrationBuilder.AlterColumn<int>(
                name: "MarkedByUserId",
                table: "ChangeRequestRuns",
                type: "int",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "MarkedAtUtc",
                table: "ChangeRequestRuns",
                type: "datetimeoffset",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)),
                oldClrType: typeof(DateTimeOffset),
                oldType: "datetimeoffset",
                oldNullable: true);
        }
    }
}
