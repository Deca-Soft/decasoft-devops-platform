using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReviewRetentionByConversation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(ReviewRetention.Exec(Procedure));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(ReviewRetention.Exec(ReviewRetention.Procedure(ReviewRetention.ReviewDeletes)));
        }

        // Only the chains this conversation ran or saved go with it (docs/23 §4.4 "Storage"); the request's other conversations keep
        // theirs, and a chain a kept chain points at (a carried answer, a duplicate) stays with it. Frozen with the migration.
        private const string Procedure = """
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
                DECLARE @Chains TABLE ([Id] int PRIMARY KEY);
                BEGIN TRANSACTION;
                IF EXISTS (
                    SELECT 1 FROM [dbo].[Conversations] c WITH (UPDLOCK, HOLDLOCK)
                    WHERE c.[Id] = @ConversationId
                        AND c.[LastActivityUtc] < @Cutoff
                        AND NOT EXISTS (
                            SELECT 1 FROM [dbo].[AgentTurns] t WITH (UPDLOCK, HOLDLOCK)
                            JOIN [dbo].[Conversations] b ON b.[Id] = t.[ConversationId]
                            WHERE (b.[Id] = c.[Id] OR b.[DraftChangeRequestId] = c.[DraftChangeRequestId]) AND t.[Status] IN (N'Queued', N'Running'))
                        AND (c.[DraftChangeRequestId] IS NULL OR NOT EXISTS (
                            SELECT 1 FROM [dbo].[AuditEntries] a WITH (READCOMMITTEDLOCK)
                            WHERE a.[ChangeRequestId] = c.[DraftChangeRequestId] AND a.[Action] = N'change_request.submitted')))
                BEGIN
                    SELECT @DraftChangeRequestId = [DraftChangeRequestId] FROM [dbo].[Conversations] WHERE [Id] = @ConversationId;
                    INSERT INTO @Chains ([Id])
                        SELECT r.[Id] FROM [dbo].[ReviewChains] r
                        WHERE r.[ChangeRequestId] = @DraftChangeRequestId
                            AND (EXISTS (SELECT 1 FROM [dbo].[AgentTurns] t WHERE t.[ChainId] = r.[Id] AND t.[ConversationId] = @ConversationId)
                                OR EXISTS (SELECT 1 FROM [dbo].[AuditEntries] a WITH (READCOMMITTEDLOCK) WHERE a.[ReviewChainId] = r.[Id] AND a.[ConversationId] = @ConversationId));
                    WHILE 1 = 1
                    BEGIN
                        DELETE k FROM @Chains k
                        WHERE EXISTS (
                                SELECT 1 FROM [dbo].[ReviewFindings] f
                                JOIN [dbo].[ReviewFindings] o ON o.[DuplicateOfFindingId] = f.[Id] OR o.[DisputesFindingId] = f.[Id]
                                WHERE f.[ChainId] = k.[Id] AND o.[ChainId] NOT IN (SELECT [Id] FROM @Chains))
                            OR EXISTS (
                                SELECT 1 FROM [dbo].[ReviewFindingAnswers] a
                                JOIN [dbo].[ReviewFindings] f ON f.[Id] = a.[FindingId]
                                JOIN [dbo].[ReviewFindingAnswers] o ON o.[CarriedFromAnswerId] = a.[Id]
                                JOIN [dbo].[ReviewFindings] g ON g.[Id] = o.[FindingId]
                                WHERE f.[ChainId] = k.[Id] AND g.[ChainId] NOT IN (SELECT [Id] FROM @Chains));
                        IF @@ROWCOUNT = 0 BREAK;
                    END;
                    DELETE a FROM [dbo].[ReviewFindingAnswers] a JOIN [dbo].[ReviewFindings] f ON f.[Id] = a.[FindingId] WHERE f.[ChainId] IN (SELECT [Id] FROM @Chains);
                    DELETE FROM [dbo].[ReviewInformationalAcks] WHERE [ChainId] IN (SELECT [Id] FROM @Chains);
                    DELETE FROM [dbo].[ReviewFindings] WHERE [ChainId] IN (SELECT [Id] FROM @Chains);
                    DELETE FROM [dbo].[ReviewStepOutcomes] WHERE [ChainId] IN (SELECT [Id] FROM @Chains);
                    DELETE FROM [dbo].[ReviewStepStarts] WHERE [ChainId] IN (SELECT [Id] FROM @Chains);
                    DELETE FROM [dbo].[ReviewChains] WHERE [Id] IN (SELECT [Id] FROM @Chains);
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
    }
}
