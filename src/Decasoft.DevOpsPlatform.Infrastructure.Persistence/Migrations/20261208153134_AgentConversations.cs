using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AgentConversations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The filtered indexes need it, and the procedure keeps the setting it was created with; sqlcmd without -I turns it off.
            migrationBuilder.Sql("SET QUOTED_IDENTIFIER ON;");

            migrationBuilder.AddColumn<string>(
                name: "ReviewerPromptVersion",
                table: "AuditEntries",
                type: "char(64)",
                unicode: false,
                fixedLength: true,
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Conversations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PublicId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreationKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerUserId = table.Column<int>(type: "int", nullable: false),
                    DraftChangeRequestId = table.Column<int>(type: "int", nullable: true),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    CloseReason = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    PromptVersion = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: true),
                    CountedRefusals = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastActivityUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Conversations", x => x.Id);
                    table.CheckConstraint("CK_Conversations_PromptVersion", "[PromptVersion] NOT LIKE '%[^0-9a-f]%' COLLATE Latin1_General_100_BIN2");
                    table.CheckConstraint("CK_Conversations_Status", "[Status] COLLATE Latin1_General_100_BIN2 IN (N'Open', N'Closed', N'ReadOnly')");
                    table.ForeignKey(
                        name: "FK_Conversations_ChangeRequests_DraftChangeRequestId",
                        column: x => x.DraftChangeRequestId,
                        principalTable: "ChangeRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Conversations_Users_OwnerUserId",
                        column: x => x.OwnerUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PromptVersions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PromptVersion = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    Role = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    PromptBytes = table.Column<int>(type: "int", nullable: false),
                    FallbackModels = table.Column<string>(type: "varchar(512)", unicode: false, maxLength: 512, nullable: true),
                    LastClaimUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PromptVersions", x => x.Id);
                    table.CheckConstraint("CK_PromptVersions_PromptBytes", "[PromptBytes] > 0");
                    table.CheckConstraint("CK_PromptVersions_PromptVersion", "[PromptVersion] NOT LIKE '%[^0-9a-f]%' COLLATE Latin1_General_100_BIN2");
                });

            migrationBuilder.CreateTable(
                name: "AgentTurns",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CreationKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConversationId = table.Column<int>(type: "int", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    ChainId = table.Column<int>(type: "int", nullable: true),
                    Step = table.Column<byte>(type: "tinyint", nullable: true),
                    ReviewerRole = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: true),
                    PromptVersion = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: true),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    LeaseOwner = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LeaseExpiresAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Attempt = table.Column<byte>(type: "tinyint", nullable: false),
                    DeadlineUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CancelRequested = table.Column<bool>(type: "bit", nullable: false),
                    ModelCalls = table.Column<int>(type: "int", nullable: false),
                    ToolCalls = table.Column<int>(type: "int", nullable: false),
                    ErrorCode = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgentTurns", x => x.Id);
                    table.UniqueConstraint("AK_AgentTurns_Id_ConversationId", x => new { x.Id, x.ConversationId });
                    table.CheckConstraint("CK_AgentTurns_Counts", "[ModelCalls] >= 0 AND [ToolCalls] >= 0");
                    table.CheckConstraint("CK_AgentTurns_ErrorCode", "[ErrorCode] NOT LIKE '%[^a-z0-9._]%' COLLATE Latin1_General_100_BIN2");
                    table.CheckConstraint("CK_AgentTurns_Kind", "[Kind] COLLATE Latin1_General_100_BIN2 IN (N'Chat', N'Review')");
                    table.CheckConstraint("CK_AgentTurns_PromptVersion", "[PromptVersion] NOT LIKE '%[^0-9a-f]%' COLLATE Latin1_General_100_BIN2");
                    table.CheckConstraint("CK_AgentTurns_Status", "[Status] COLLATE Latin1_General_100_BIN2 IN (N'Queued', N'Running', N'Completed', N'Failed', N'Cancelled', N'Refused', N'LimitReached', N'TimedOut', N'Interrupted')");
                    table.ForeignKey(
                        name: "FK_AgentTurns_Conversations_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "Conversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ConversationMessages",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CreationKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConversationId = table.Column<int>(type: "int", nullable: false),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    Role = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Origin = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ContentSha256 = table.Column<byte[]>(type: "binary(32)", fixedLength: true, maxLength: 32, nullable: false),
                    InContext = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConversationMessages", x => x.Id);
                    table.CheckConstraint("CK_ConversationMessages_Origin", "[Origin] COLLATE Latin1_General_100_BIN2 IN (N'UserTyped', N'Notice', N'ToolResults', N'ModelResponse', N'SystemNotice')");
                    table.CheckConstraint("CK_ConversationMessages_Role", "[Role] COLLATE Latin1_General_100_BIN2 IN (N'User', N'Assistant', N'System')");
                    table.CheckConstraint("CK_ConversationMessages_Sequence", "[Sequence] > 0");
                    table.ForeignKey(
                        name: "FK_ConversationMessages_Conversations_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "Conversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AgentModelCalls",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    TurnId = table.Column<int>(type: "int", nullable: false),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    Attempt = table.Column<byte>(type: "tinyint", nullable: false),
                    StopReason = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: true),
                    ServedModel = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    UsageJson = table.Column<string>(type: "nvarchar(max)", maxLength: 16384, nullable: true),
                    CacheReadTokens = table.Column<long>(type: "bigint", nullable: false),
                    CacheWriteTokens = table.Column<long>(type: "bigint", nullable: false),
                    SettledMicroUsd = table.Column<long>(type: "bigint", nullable: false),
                    SystemNoticeCode = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    CompletedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgentModelCalls", x => x.Id);
                    table.CheckConstraint("CK_AgentModelCalls_Amounts", "[CacheReadTokens] >= 0 AND [CacheWriteTokens] >= 0 AND [SettledMicroUsd] >= 0");
                    table.CheckConstraint("CK_AgentModelCalls_SystemNoticeCode", "[SystemNoticeCode] NOT LIKE '%[^a-z0-9._]%' COLLATE Latin1_General_100_BIN2");
                    table.ForeignKey(
                        name: "FK_AgentModelCalls_AgentTurns_TurnId",
                        column: x => x.TurnId,
                        principalTable: "AgentTurns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AgentToolCallStarts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ConversationId = table.Column<int>(type: "int", nullable: false),
                    ToolUseId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    TurnId = table.Column<int>(type: "int", nullable: false),
                    ToolName = table.Column<string>(type: "varchar(96)", unicode: false, maxLength: 96, nullable: false),
                    InputJson = table.Column<string>(type: "nvarchar(max)", maxLength: 262144, nullable: false),
                    InputSha256 = table.Column<byte[]>(type: "binary(32)", fixedLength: true, maxLength: 32, nullable: false),
                    StartedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgentToolCallStarts", x => x.Id);
                    table.UniqueConstraint("AK_AgentToolCallStarts_ConversationId_ToolUseId", x => new { x.ConversationId, x.ToolUseId });
                    table.CheckConstraint("CK_AgentToolCallStarts_ToolName", "[ToolName] <> '' AND [ToolName] NOT LIKE '%[^A-Za-z0-9_-]%' COLLATE Latin1_General_100_BIN2");
                    table.CheckConstraint("CK_AgentToolCallStarts_ToolUseId", "[ToolUseId] <> '' AND [ToolUseId] NOT LIKE '%[^A-Za-z0-9_-]%' COLLATE Latin1_General_100_BIN2");
                    table.ForeignKey(
                        name: "FK_AgentToolCallStarts_AgentTurns_TurnId_ConversationId",
                        columns: x => new { x.TurnId, x.ConversationId },
                        principalTable: "AgentTurns",
                        principalColumns: new[] { "Id", "ConversationId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AgentToolCallStarts_Conversations_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "Conversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AgentToolCallResults",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ConversationId = table.Column<int>(type: "int", nullable: false),
                    ToolUseId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    ResultJson = table.Column<string>(type: "nvarchar(max)", maxLength: 262144, nullable: false),
                    ResultSha256 = table.Column<byte[]>(type: "binary(32)", fixedLength: true, maxLength: 32, nullable: false),
                    IsError = table.Column<bool>(type: "bit", nullable: false),
                    Code = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    CompletedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgentToolCallResults", x => x.Id);
                    table.CheckConstraint("CK_AgentToolCallResults_Code", "[Code] NOT LIKE '%[^a-z0-9._]%' COLLATE Latin1_General_100_BIN2");
                    table.CheckConstraint("CK_AgentToolCallResults_ToolUseId", "[ToolUseId] <> '' AND [ToolUseId] NOT LIKE '%[^A-Za-z0-9_-]%' COLLATE Latin1_General_100_BIN2");
                    table.ForeignKey(
                        name: "FK_AgentToolCallResults_AgentToolCallStarts_ConversationId_ToolUseId",
                        columns: x => new { x.ConversationId, x.ToolUseId },
                        principalTable: "AgentToolCallStarts",
                        principalColumns: new[] { "ConversationId", "ToolUseId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AgentToolCallResults_Conversations_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "Conversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "UX_AgentModelCalls_TurnId_Sequence_Attempt",
                table: "AgentModelCalls",
                columns: new[] { "TurnId", "Sequence", "Attempt" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_AgentToolCallResults_ConversationId_ToolUseId",
                table: "AgentToolCallResults",
                columns: new[] { "ConversationId", "ToolUseId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AgentToolCallStarts_TurnId_ConversationId",
                table: "AgentToolCallStarts",
                columns: new[] { "TurnId", "ConversationId" });

            migrationBuilder.CreateIndex(
                name: "IX_AgentTurns_ConversationId_Id",
                table: "AgentTurns",
                columns: new[] { "ConversationId", "Id" });

            migrationBuilder.CreateIndex(
                name: "UX_AgentTurns_ActivePerConversation",
                table: "AgentTurns",
                column: "ConversationId",
                unique: true,
                filter: "[Status] IN (N'Queued', N'Running')");

            migrationBuilder.CreateIndex(
                name: "UX_AgentTurns_CreationKey",
                table: "AgentTurns",
                column: "CreationKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_ConversationMessages_ConversationId_Sequence",
                table: "ConversationMessages",
                columns: new[] { "ConversationId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_ConversationMessages_CreationKey",
                table: "ConversationMessages",
                column: "CreationKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Conversations_DraftChangeRequestId",
                table: "Conversations",
                column: "DraftChangeRequestId",
                filter: "[DraftChangeRequestId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Conversations_LastActivityUtc_Id",
                table: "Conversations",
                columns: new[] { "LastActivityUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_Conversations_OwnerUserId_Id",
                table: "Conversations",
                columns: new[] { "OwnerUserId", "Id" });

            migrationBuilder.CreateIndex(
                name: "UX_Conversations_CreationKey",
                table: "Conversations",
                column: "CreationKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_Conversations_PublicId",
                table: "Conversations",
                column: "PublicId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_PromptVersions_PromptVersion",
                table: "PromptVersions",
                column: "PromptVersion",
                unique: true);

            // Each statement through EXEC: a SQL script compiles the whole migration as one batch, before the tables exist (DOP-150).
            migrationBuilder.Sql(Exec(
                "ALTER TABLE [AuditEntries] ADD CONSTRAINT [CK_AuditEntries_ReviewerPromptVersion] "
                + "CHECK ([ReviewerPromptVersion] NOT LIKE '%[^0-9a-f]%' COLLATE Latin1_General_100_BIN2)"));
            migrationBuilder.Sql(Exec(RetentionProcedure));

            // The runtime identity's role (docs/22 "Database user"): read and write, except that the transcript tables are
            // insert-only. Only the retention procedure deletes from them, and ownership chaining skips the DENY inside it.
            migrationBuilder.Sql($"IF DATABASE_PRINCIPAL_ID(N'{RuntimeRole}') IS NULL {Exec($"CREATE ROLE [{RuntimeRole}]")}");
            migrationBuilder.Sql(Exec($"GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[dbo] TO [{RuntimeRole}]"));
            foreach (var table in InsertOnlyTables)
            {
                migrationBuilder.Sql(Exec($"DENY UPDATE, DELETE ON [dbo].[{table}] TO [{RuntimeRole}]"));
            }

            migrationBuilder.Sql(Exec($"GRANT EXECUTE ON [dbo].[DeleteExpiredConversation] TO [{RuntimeRole}]"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // A ledger only hides a dropped column, so a later Up would add an empty one beside a recorded prompt version.
            migrationBuilder.Sql(Exec(
                "IF EXISTS (SELECT 1 FROM [AuditEntries] WHERE [ReviewerPromptVersion] IS NOT NULL) "
                + "THROW 50000, N'AgentConversations cannot be reverted while AuditEntries holds a reviewer prompt version.', 1;"));

            // A later Up restarts IDENTITY at 1, so a ledger row would then name somebody else's new conversation or turn.
            migrationBuilder.Sql(Exec(
                "IF EXISTS (SELECT 1 FROM [Conversations]) OR EXISTS (SELECT 1 FROM [AuditEntries] WHERE [ConversationId] IS NOT NULL OR [AgentTurnId] IS NOT NULL) "
                + "THROW 50000, N'AgentConversations cannot be reverted while a conversation exists or AuditEntries names one.', 1;"));

            // A role with members can't be dropped: a deployed identity stays in it until someone removes it on purpose.
            migrationBuilder.Sql($"IF DATABASE_PRINCIPAL_ID(N'{RuntimeRole}') IS NOT NULL {Exec($"DROP ROLE [{RuntimeRole}]")}");
            migrationBuilder.Sql(Exec("DROP PROCEDURE IF EXISTS [dbo].[DeleteExpiredConversation]"));

            migrationBuilder.DropTable(
                name: "AgentModelCalls");

            migrationBuilder.DropTable(
                name: "AgentToolCallResults");

            migrationBuilder.DropTable(
                name: "AgentToolCallStarts");

            migrationBuilder.DropTable(
                name: "ConversationMessages");

            migrationBuilder.DropTable(
                name: "PromptVersions");

            migrationBuilder.DropTable(
                name: "AgentTurns");

            migrationBuilder.DropTable(
                name: "Conversations");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AuditEntries_ReviewerPromptVersion",
                table: "AuditEntries");

            migrationBuilder.DropColumn(
                name: "ReviewerPromptVersion",
                table: "AuditEntries");
        }

        private const string RuntimeRole = "devopsapp_runtime";

        private static readonly string[] InsertOnlyTables = ["ConversationMessages", "AgentToolCallStarts", "AgentToolCallResults", "AgentModelCalls"];

        // Frozen with the migration. Eligibility is checked again under the conversation's update lock, and the ledger is read with
        // locks so a submission in flight is waited for, not read past: a turn or submission after the job's list keeps it (D3).
        private const string RetentionProcedure = """
            CREATE PROCEDURE [dbo].[DeleteExpiredConversation]
                @ConversationId int, @RetentionDays int, @NowUtc datetimeoffset, @Deleted int OUTPUT
            AS
            BEGIN
                SET NOCOUNT ON;
                SET XACT_ABORT ON;
                SET @Deleted = 0;
                IF @RetentionDays IS NULL OR @RetentionDays < 90 OR @NowUtc IS NULL
                    THROW 50000, N'A transcript is kept at least 90 days.', 1;
                -- Only a time ahead of this clock shortens the minimum; synced clocks differ by seconds, not minutes.
                IF @NowUtc > TODATETIMEOFFSET(DATEADD(minute, 5, SYSUTCDATETIME()), 0)
                    THROW 50000, N'The time given is more than 5 minutes ahead of the database clock.', 1;

                DECLARE @Cutoff datetimeoffset = DATEADD(day, -@RetentionDays, @NowUtc);
                BEGIN TRANSACTION;
                IF EXISTS (
                    SELECT 1 FROM [dbo].[Conversations] c WITH (UPDLOCK, HOLDLOCK)
                    WHERE c.[Id] = @ConversationId
                        AND c.[LastActivityUtc] < @Cutoff
                        AND NOT EXISTS (
                            SELECT 1 FROM [dbo].[AgentTurns] t WITH (UPDLOCK, HOLDLOCK)
                            WHERE t.[ConversationId] = c.[Id] AND t.[Status] IN (N'Queued', N'Running'))
                        AND (c.[DraftChangeRequestId] IS NULL OR NOT EXISTS (
                            SELECT 1 FROM [dbo].[AuditEntries] a WITH (READCOMMITTEDLOCK)
                            WHERE a.[ChangeRequestId] = c.[DraftChangeRequestId] AND a.[Action] = N'change_request.submitted')))
                BEGIN
                    DELETE FROM [dbo].[AgentToolCallResults] WHERE [ConversationId] = @ConversationId;
                    DELETE FROM [dbo].[AgentToolCallStarts] WHERE [ConversationId] = @ConversationId;
                    DELETE FROM [dbo].[AgentModelCalls] WHERE [TurnId] IN (SELECT [Id] FROM [dbo].[AgentTurns] WHERE [ConversationId] = @ConversationId);
                    DELETE FROM [dbo].[AgentTurns] WHERE [ConversationId] = @ConversationId;
                    DELETE FROM [dbo].[ConversationMessages] WHERE [ConversationId] = @ConversationId;
                    DELETE FROM [dbo].[Conversations] WHERE [Id] = @ConversationId;
                    SET @Deleted = 1;
                END;
                COMMIT TRANSACTION;
            END
            """;

        private static string Exec(string statement) => $"EXEC(N'{statement.Replace("'", "''", StringComparison.Ordinal)}');";
    }
}
