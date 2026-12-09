using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReviewRetention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(Exec(Procedure(ReviewDeletes)));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(Exec(Procedure(string.Empty)));
        }

        // A conversation is deleted only while its draft request was never submitted, so every chain of that request belongs to a
        // never-submitted draft version (docs/23 §4.4 "Storage"). Frozen with the migration, like the procedure it changes.
        internal const string ReviewDeletes = """
                    SELECT @DraftChangeRequestId = [DraftChangeRequestId] FROM [dbo].[Conversations] WHERE [Id] = @ConversationId;
                    DELETE a FROM [dbo].[ReviewFindingAnswers] a JOIN [dbo].[ReviewFindings] f ON f.[Id] = a.[FindingId]
                        JOIN [dbo].[ReviewChains] r ON r.[Id] = f.[ChainId] WHERE r.[ChangeRequestId] = @DraftChangeRequestId;
                    DELETE k FROM [dbo].[ReviewInformationalAcks] k JOIN [dbo].[ReviewChains] r ON r.[Id] = k.[ChainId] WHERE r.[ChangeRequestId] = @DraftChangeRequestId;
                    DELETE f FROM [dbo].[ReviewFindings] f JOIN [dbo].[ReviewChains] r ON r.[Id] = f.[ChainId] WHERE r.[ChangeRequestId] = @DraftChangeRequestId;
                    DELETE o FROM [dbo].[ReviewStepOutcomes] o JOIN [dbo].[ReviewChains] r ON r.[Id] = o.[ChainId] WHERE r.[ChangeRequestId] = @DraftChangeRequestId;
                    DELETE s FROM [dbo].[ReviewStepStarts] s JOIN [dbo].[ReviewChains] r ON r.[Id] = s.[ChainId] WHERE r.[ChangeRequestId] = @DraftChangeRequestId;
                    DELETE FROM [dbo].[ReviewChains] WHERE [ChangeRequestId] = @DraftChangeRequestId;

            """;

        internal static string Procedure(string reviewDeletes) => $"""
            ALTER PROCEDURE [dbo].[DeleteExpiredConversation]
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
                DECLARE @DraftChangeRequestId int;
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
            {reviewDeletes}        DELETE FROM [dbo].[AgentToolCallResults] WHERE [ConversationId] = @ConversationId;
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

        // Through EXEC: a SQL script compiles each migration as one batch, and ALTER PROCEDURE must start its batch (DOP-150).
        internal static string Exec(string statement) => $"EXEC(N'{statement.Replace("'", "''", StringComparison.Ordinal)}');";
    }
}
