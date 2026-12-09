using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReviewStorage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // sqlcmd without -I turns it off, and the scripts run that way (DOP-150).
            migrationBuilder.Sql("SET QUOTED_IDENTIFIER ON;");

            migrationBuilder.CreateTable(
                name: "ReviewChains",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CreationKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ChangeRequestId = table.Column<int>(type: "int", nullable: false),
                    RequestVersion = table.Column<int>(type: "int", nullable: false),
                    Side = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Run = table.Column<int>(type: "int", nullable: false),
                    StartedByUserId = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReviewChains", x => x.Id);
                    table.CheckConstraint("CK_ReviewChains_Numbers", "[RequestVersion] > 0 AND [Run] > 0");
                    table.CheckConstraint("CK_ReviewChains_Side", "[Side] COLLATE Latin1_General_100_BIN2 IN (N'Requester', N'Approver')");
                    table.ForeignKey(
                        name: "FK_ReviewChains_ChangeRequests_ChangeRequestId",
                        column: x => x.ChangeRequestId,
                        principalTable: "ChangeRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReviewChains_Users_StartedByUserId",
                        column: x => x.StartedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReviewChainStarts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<int>(type: "int", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Count = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReviewChainStarts", x => x.Id);
                    table.CheckConstraint("CK_ReviewChainStarts_Count", "[Count] >= 0");
                    table.ForeignKey(
                        name: "FK_ReviewChainStarts_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReviewFindings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ChainId = table.Column<int>(type: "int", nullable: false),
                    Step = table.Column<int>(type: "int", nullable: false),
                    Code = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Tier = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Field = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    SubjectSha256 = table.Column<byte[]>(type: "binary(32)", fixedLength: true, maxLength: 32, nullable: false),
                    EvidenceRefsJson = table.Column<string>(type: "nvarchar(max)", maxLength: 16384, nullable: false),
                    DisputesFindingId = table.Column<int>(type: "int", nullable: true),
                    DuplicateOfFindingId = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReviewFindings", x => x.Id);
                    table.CheckConstraint("CK_ReviewFindings_Code", "[Code] COLLATE Latin1_General_100_BIN2 IN (N'target_not_named', N'parameter_not_from_requester', N'value_from_azure_text', N'change_larger_than_asked', N'production_environment', N'production_target', N'security_sensitive_field')");
                    table.CheckConstraint("CK_ReviewFindings_Dispute", "[DisputesFindingId] IS NULL OR [Step] = 3");
                    table.CheckConstraint("CK_ReviewFindings_Step", "[Step] BETWEEN 0 AND 3");
                    table.CheckConstraint("CK_ReviewFindings_Tier", "[Tier] COLLATE Latin1_General_100_BIN2 IN (N'MustAnswer', N'Informational')");
                    table.ForeignKey(
                        name: "FK_ReviewFindings_ReviewChains_ChainId",
                        column: x => x.ChainId,
                        principalTable: "ReviewChains",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReviewFindings_ReviewFindings_DisputesFindingId",
                        column: x => x.DisputesFindingId,
                        principalTable: "ReviewFindings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReviewFindings_ReviewFindings_DuplicateOfFindingId",
                        column: x => x.DuplicateOfFindingId,
                        principalTable: "ReviewFindings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReviewInformationalAcks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ChainId = table.Column<int>(type: "int", nullable: false),
                    UserId = table.Column<int>(type: "int", nullable: false),
                    AcknowledgedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReviewInformationalAcks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReviewInformationalAcks_ReviewChains_ChainId",
                        column: x => x.ChainId,
                        principalTable: "ReviewChains",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReviewInformationalAcks_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReviewStepOutcomes",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ChainId = table.Column<int>(type: "int", nullable: false),
                    Step = table.Column<int>(type: "int", nullable: false),
                    Outcome = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    ReasonCode = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    PromptVersion = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: true),
                    RefusedFindingCount = table.Column<int>(type: "int", nullable: false),
                    CutCount = table.Column<int>(type: "int", nullable: false),
                    CompletedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReviewStepOutcomes", x => x.Id);
                    table.CheckConstraint("CK_ReviewStepOutcomes_Counts", "[RefusedFindingCount] >= 0 AND [CutCount] >= 0");
                    table.CheckConstraint("CK_ReviewStepOutcomes_Outcome", "[Outcome] COLLATE Latin1_General_100_BIN2 IN (N'Ran', N'NotNeeded', N'NotFinished', N'Failed', N'LimitReached', N'CapReached')");
                    table.CheckConstraint("CK_ReviewStepOutcomes_PromptVersion", "[PromptVersion] NOT LIKE '%[^0-9a-f]%' COLLATE Latin1_General_100_BIN2");
                    table.CheckConstraint("CK_ReviewStepOutcomes_ReasonCode", "[ReasonCode] NOT LIKE '%[^a-z0-9._]%' COLLATE Latin1_General_100_BIN2");
                    table.CheckConstraint("CK_ReviewStepOutcomes_Step", "[Step] BETWEEN 0 AND 3");
                    table.ForeignKey(
                        name: "FK_ReviewStepOutcomes_ReviewChains_ChainId",
                        column: x => x.ChainId,
                        principalTable: "ReviewChains",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReviewStepStarts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ChainId = table.Column<int>(type: "int", nullable: false),
                    Step = table.Column<int>(type: "int", nullable: false),
                    ReviewerRole = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    TurnId = table.Column<int>(type: "int", nullable: false),
                    InputSha256 = table.Column<byte[]>(type: "binary(32)", fixedLength: true, maxLength: 32, nullable: false),
                    StartedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReviewStepStarts", x => x.Id);
                    table.CheckConstraint("CK_ReviewStepStarts_ReviewerRole", "[ReviewerRole] COLLATE Latin1_General_100_BIN2 IN (N'Requester1', N'Requester2', N'Requester3', N'Approver1', N'Approver2', N'Approver3')");
                    table.CheckConstraint("CK_ReviewStepStarts_Step", "[Step] BETWEEN 1 AND 3");
                    table.ForeignKey(
                        name: "FK_ReviewStepStarts_ReviewChains_ChainId",
                        column: x => x.ChainId,
                        principalTable: "ReviewChains",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReviewFindingAnswers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    FindingId = table.Column<int>(type: "int", nullable: false),
                    UserId = table.Column<int>(type: "int", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    CarriedFromAnswerId = table.Column<int>(type: "int", nullable: true),
                    AnsweredAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReviewFindingAnswers", x => x.Id);
                    table.CheckConstraint("CK_ReviewFindingAnswers_Kind", "[Kind] COLLATE Latin1_General_100_BIN2 IN (N'Reason', N'ProductionConfirmed')");
                    table.CheckConstraint("CK_ReviewFindingAnswers_Reason", "([Kind] = N'Reason' AND [Reason] IS NOT NULL) OR ([Kind] = N'ProductionConfirmed' AND [Reason] IS NULL)");
                    table.ForeignKey(
                        name: "FK_ReviewFindingAnswers_ReviewFindingAnswers_CarriedFromAnswerId",
                        column: x => x.CarriedFromAnswerId,
                        principalTable: "ReviewFindingAnswers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReviewFindingAnswers_ReviewFindings_FindingId",
                        column: x => x.FindingId,
                        principalTable: "ReviewFindings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReviewFindingAnswers_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReviewChains_StartedByUserId",
                table: "ReviewChains",
                column: "StartedByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_ReviewChains_ChangeRequestId_RequestVersion_Side_Run",
                table: "ReviewChains",
                columns: new[] { "ChangeRequestId", "RequestVersion", "Side", "Run" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_ReviewChains_CreationKey",
                table: "ReviewChains",
                column: "CreationKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_ReviewChainStarts_UserId_Day",
                table: "ReviewChainStarts",
                columns: new[] { "UserId", "Day" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReviewFindingAnswers_CarriedFromAnswerId",
                table: "ReviewFindingAnswers",
                column: "CarriedFromAnswerId");

            migrationBuilder.CreateIndex(
                name: "IX_ReviewFindingAnswers_UserId",
                table: "ReviewFindingAnswers",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "UX_ReviewFindingAnswers_FindingId",
                table: "ReviewFindingAnswers",
                column: "FindingId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReviewFindings_ChainId_Step_Id",
                table: "ReviewFindings",
                columns: new[] { "ChainId", "Step", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_ReviewFindings_DisputesFindingId",
                table: "ReviewFindings",
                column: "DisputesFindingId");

            migrationBuilder.CreateIndex(
                name: "IX_ReviewFindings_DuplicateOfFindingId",
                table: "ReviewFindings",
                column: "DuplicateOfFindingId");

            migrationBuilder.CreateIndex(
                name: "IX_ReviewInformationalAcks_UserId",
                table: "ReviewInformationalAcks",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "UX_ReviewInformationalAcks_ChainId",
                table: "ReviewInformationalAcks",
                column: "ChainId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_ReviewStepOutcomes_ChainId_Step",
                table: "ReviewStepOutcomes",
                columns: new[] { "ChainId", "Step" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_ReviewStepStarts_ChainId_Step",
                table: "ReviewStepStarts",
                columns: new[] { "ChainId", "Step" },
                unique: true);

            // The runtime role (docs/23 §4.4 "Storage"): the review tables are insert-only change records, and the daily cap's
            // counter changes only by its conditional UPDATE. Each statement through EXEC: a script compiles the migration as one batch.
            foreach (var table in InsertOnlyTables)
            {
                migrationBuilder.Sql(Exec($"DENY UPDATE, DELETE ON [dbo].[{table}] TO [{RuntimeRole}]"));
            }

            migrationBuilder.Sql(Exec($"DENY DELETE ON [dbo].[ReviewChainStarts] TO [{RuntimeRole}]"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // A later Up restarts IDENTITY at 1, so a review turn's ChainId would then name another request's chain.
            migrationBuilder.Sql(Exec(
                "IF EXISTS (SELECT 1 FROM [ReviewChains]) OR EXISTS (SELECT 1 FROM [AgentTurns] WHERE [ChainId] IS NOT NULL) "
                + "THROW 50000, N'ReviewStorage cannot be reverted while a review chain exists or a turn names one.', 1;"));

            migrationBuilder.DropTable(
                name: "ReviewChainStarts");

            migrationBuilder.DropTable(
                name: "ReviewFindingAnswers");

            migrationBuilder.DropTable(
                name: "ReviewInformationalAcks");

            migrationBuilder.DropTable(
                name: "ReviewStepOutcomes");

            migrationBuilder.DropTable(
                name: "ReviewStepStarts");

            migrationBuilder.DropTable(
                name: "ReviewFindings");

            migrationBuilder.DropTable(
                name: "ReviewChains");
        }

        private const string RuntimeRole = "devopsapp_runtime";

        private static readonly string[] InsertOnlyTables =
            ["ReviewChains", "ReviewStepStarts", "ReviewStepOutcomes", "ReviewFindings", "ReviewFindingAnswers", "ReviewInformationalAcks"];

        private static string Exec(string statement) => $"EXEC(N'{statement.Replace("'", "''", StringComparison.Ordinal)}');";
    }
}
