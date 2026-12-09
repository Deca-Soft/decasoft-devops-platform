using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence.Requests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Conversations;

// No foreign key from AuditEntries to these tables, now or later: retention deletes them while the ledger rows stay (docs/23 §7).
// No cascade either: a table the retention procedure missed refuses the delete instead of vanishing with it.
internal sealed class ConversationConfiguration : IEntityTypeConfiguration<Conversation>
{
    public void Configure(EntityTypeBuilder<Conversation> builder)
    {
        builder.ToTable("Conversations", table =>
        {
            table.HasCheckConstraint("CK_Conversations_Status", EnumColumn.IsOneOf<ConversationStatus>("Status"));
            table.HasCheckConstraint("CK_Conversations_PromptVersion", BundleHashColumn.IsLowerHex("PromptVersion"));
            table.HasCheckConstraint("CK_Conversations_Draft", "([DraftVersion] = 0 AND [DraftJson] IS NULL) OR ([DraftVersion] > 0 AND [DraftJson] IS NOT NULL)");
        });
        builder.HasKey(c => c.Id);

        builder.Property(c => c.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(c => c.CloseReason).HasMaxLength(Conversation.CloseReasonMaxLength).IsUnicode(false);
        builder.Property(c => c.PromptVersion).HasMaxLength(AgentPromptVersion.PromptVersionLength).IsFixedLength().IsUnicode(false);
        builder.Property(c => c.Version).IsConcurrencyToken();

        builder.HasIndex(c => c.CreationKey).IsUnique().HasDatabaseName("UX_Conversations_CreationKey");
        builder.HasIndex(c => c.PublicId).IsUnique().HasDatabaseName("UX_Conversations_PublicId");
        builder.HasIndex(c => new { c.OwnerUserId, c.Id }).HasDatabaseName("IX_Conversations_OwnerUserId_Id");
        builder.HasIndex(c => new { c.LastActivityUtc, c.Id }).HasDatabaseName("IX_Conversations_LastActivityUtc_Id");
        builder.HasIndex(c => c.DraftChangeRequestId).HasFilter("[DraftChangeRequestId] IS NOT NULL").HasDatabaseName("IX_Conversations_DraftChangeRequestId");

        builder.HasOne<User>().WithMany().HasForeignKey(c => c.OwnerUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ChangeRequest>().WithMany().HasForeignKey(c => c.DraftChangeRequestId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ConversationMessageConfiguration : IEntityTypeConfiguration<ConversationMessage>
{
    public void Configure(EntityTypeBuilder<ConversationMessage> builder)
    {
        builder.ToTable("ConversationMessages", table =>
        {
            table.HasCheckConstraint("CK_ConversationMessages_Role", EnumColumn.IsOneOf<MessageRole>("Role"));
            table.HasCheckConstraint("CK_ConversationMessages_Origin", EnumColumn.IsOneOf<MessageOrigin>("Origin"));
            table.HasCheckConstraint("CK_ConversationMessages_Sequence", "[Sequence] > 0");
            table.HasCheckConstraint("CK_ConversationMessages_ForAssistantSequence", "[ForAssistantSequence] IS NULL OR ([Origin] = N'ToolResults' AND [ForAssistantSequence] > 0)");
        });
        builder.HasKey(m => m.Id);

        builder.Property(m => m.Role).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(m => m.Origin).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(m => m.ContentJson).IsRequired();
        builder.Property(m => m.ContentSha256).HasMaxLength(AuditEntry.Sha256Length).IsFixedLength().IsRequired();

        builder.HasIndex(m => m.CreationKey).IsUnique().HasDatabaseName("UX_ConversationMessages_CreationKey");
        builder.HasIndex(m => new { m.ConversationId, m.Sequence }).IsUnique().HasDatabaseName("UX_ConversationMessages_ConversationId_Sequence");
        builder.HasIndex(m => new { m.ConversationId, m.ForAssistantSequence })
            .IsUnique()
            .HasFilter("[ForAssistantSequence] IS NOT NULL")
            .HasDatabaseName("UX_ConversationMessages_ConversationId_ForAssistantSequence");

        builder.HasOne<Conversation>().WithMany().HasForeignKey(m => m.ConversationId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AgentTurnConfiguration : IEntityTypeConfiguration<AgentTurn>
{
    public const string ActivePerConversationIndex = "UX_AgentTurns_ActivePerConversation";

    public void Configure(EntityTypeBuilder<AgentTurn> builder)
    {
        builder.ToTable("AgentTurns", table =>
        {
            table.HasCheckConstraint("CK_AgentTurns_Kind", EnumColumn.IsOneOf<AgentTurnKind>("Kind"));
            table.HasCheckConstraint("CK_AgentTurns_Status", EnumColumn.IsOneOf<AgentTurnStatus>("Status"));
            table.HasCheckConstraint("CK_AgentTurns_PromptVersion", BundleHashColumn.IsLowerHex("PromptVersion"));
            table.HasCheckConstraint("CK_AgentTurns_ErrorCode", $"[ErrorCode] NOT LIKE '%[^a-z0-9._]%' COLLATE {Collations.Binary}");
            table.HasCheckConstraint("CK_AgentTurns_Counts", "[ModelCalls] >= 0 AND [ToolCalls] >= 0");
            table.HasCheckConstraint("CK_AgentTurns_SenderRoles", "[SenderRoles] BETWEEN 0 AND 31");
        });
        builder.HasKey(t => t.Id);

        builder.Property(t => t.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(t => t.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(t => t.ReviewerRole).HasMaxLength(AgentTurn.ReviewerRoleMaxLength).IsUnicode(false);
        builder.Property(t => t.PromptVersion).HasMaxLength(AgentPromptVersion.PromptVersionLength).IsFixedLength().IsUnicode(false);
        builder.Property(t => t.ErrorCode).HasMaxLength(AgentTurn.ErrorCodeMaxLength).IsUnicode(false);
        builder.Property(t => t.Version).IsConcurrencyToken();

        builder.HasIndex(t => t.CreationKey).IsUnique().HasDatabaseName("UX_AgentTurns_CreationKey");

        // One answer at a time per conversation; any session writing the table needs QUOTED_IDENTIFIER ON, as SqlClient sets it.
        builder.HasIndex(t => t.ConversationId)
            .IsUnique()
            .HasFilter($"[Status] IN (N'{nameof(AgentTurnStatus.Queued)}', N'{nameof(AgentTurnStatus.Running)}')")
            .HasDatabaseName(ActivePerConversationIndex);
        builder.HasIndex(t => new { t.ConversationId, t.Id }).HasDatabaseName("IX_AgentTurns_ConversationId_Id");

        // The target of the tool-call starts' foreign key: a start's turn belongs to the start's conversation.
        builder.HasAlternateKey(t => new { t.Id, t.ConversationId }).HasName("AK_AgentTurns_Id_ConversationId");

        builder.HasOne<Conversation>().WithMany().HasForeignKey(t => t.ConversationId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AgentModelCallConfiguration : IEntityTypeConfiguration<AgentModelCall>
{
    public void Configure(EntityTypeBuilder<AgentModelCall> builder)
    {
        builder.ToTable("AgentModelCalls", table =>
        {
            table.HasCheckConstraint("CK_AgentModelCalls_SystemNoticeCode", $"[SystemNoticeCode] NOT LIKE '%[^a-z0-9._]%' COLLATE {Collations.Binary}");
            table.HasCheckConstraint("CK_AgentModelCalls_Amounts", "[CacheReadTokens] >= 0 AND [CacheWriteTokens] >= 0 AND [SettledMicroUsd] >= 0");
        });
        builder.HasKey(c => c.Id);

        builder.Property(c => c.StopReason).HasMaxLength(AgentModelCall.StopReasonMaxLength).IsUnicode(false);
        builder.Property(c => c.ServedModel).HasMaxLength(AgentModelCall.ModelMaxLength).IsUnicode(false);
        builder.Property(c => c.UsageJson).HasMaxLength(AgentModelCall.UsageMaxLength);
        builder.Property(c => c.SystemNoticeCode).HasMaxLength(AgentModelCall.SystemNoticeCodeMaxLength).IsUnicode(false);

        builder.HasIndex(c => new { c.TurnId, c.Sequence, c.Attempt }).IsUnique().HasDatabaseName("UX_AgentModelCalls_TurnId_Sequence_Attempt");

        builder.HasOne<AgentTurn>().WithMany().HasForeignKey(c => c.TurnId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AgentToolCallStartConfiguration : IEntityTypeConfiguration<AgentToolCallStart>
{
    public void Configure(EntityTypeBuilder<AgentToolCallStart> builder)
    {
        builder.ToTable("AgentToolCallStarts", table =>
        {
            table.HasCheckConstraint("CK_AgentToolCallStarts_ToolUseId", ToolColumns.IsApiIdentifier("ToolUseId"));
            table.HasCheckConstraint("CK_AgentToolCallStarts_ToolName", ToolColumns.IsApiIdentifier("ToolName"));
        });
        builder.HasKey(s => s.Id);

        ToolColumns.ToolUseId(builder.Property(s => s.ToolUseId));
        builder.Property(s => s.ToolName).HasMaxLength(AuditEntry.ToolNameMaxLength).IsUnicode(false).IsRequired();
        builder.Property(s => s.InputJson).HasMaxLength(AgentToolCallStart.JsonMaxLength).IsRequired();
        builder.Property(s => s.InputSha256).HasMaxLength(AuditEntry.Sha256Length).IsFixedLength().IsRequired();

        // A key rather than a unique index: it is also the target of the results' foreign key.
        builder.HasAlternateKey(s => new { s.ConversationId, s.ToolUseId }).HasName("AK_AgentToolCallStarts_ConversationId_ToolUseId");
        builder.HasIndex(s => new { s.TurnId, s.ConversationId }).HasDatabaseName("IX_AgentToolCallStarts_TurnId_ConversationId");

        builder.HasOne<Conversation>().WithMany().HasForeignKey(s => s.ConversationId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AgentTurn>().WithMany()
            .HasForeignKey(s => new { s.TurnId, s.ConversationId })
            .HasPrincipalKey(t => new { t.Id, t.ConversationId })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AgentToolCallResultConfiguration : IEntityTypeConfiguration<AgentToolCallResult>
{
    public void Configure(EntityTypeBuilder<AgentToolCallResult> builder)
    {
        builder.ToTable("AgentToolCallResults", table =>
        {
            table.HasCheckConstraint("CK_AgentToolCallResults_ToolUseId", ToolColumns.IsApiIdentifier("ToolUseId"));
            table.HasCheckConstraint("CK_AgentToolCallResults_Code", $"[Code] NOT LIKE '%[^a-z0-9._]%' COLLATE {Collations.Binary}");
        });
        builder.HasKey(r => r.Id);

        ToolColumns.ToolUseId(builder.Property(r => r.ToolUseId));
        builder.Property(r => r.ResultJson).HasMaxLength(AgentToolCallStart.JsonMaxLength).IsRequired();
        builder.Property(r => r.ResultSha256).HasMaxLength(AuditEntry.Sha256Length).IsFixedLength().IsRequired();
        builder.Property(r => r.Code).HasMaxLength(AgentToolCallResult.CodeMaxLength).IsUnicode(false);

        builder.HasIndex(r => new { r.ConversationId, r.ToolUseId }).IsUnique().HasDatabaseName("UX_AgentToolCallResults_ConversationId_ToolUseId");

        builder.HasOne<Conversation>().WithMany().HasForeignKey(r => r.ConversationId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AgentToolCallStart>().WithMany()
            .HasForeignKey(r => new { r.ConversationId, r.ToolUseId })
            .HasPrincipalKey(s => new { s.ConversationId, s.ToolUseId })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AgentPromptVersionConfiguration : IEntityTypeConfiguration<AgentPromptVersion>
{
    public void Configure(EntityTypeBuilder<AgentPromptVersion> builder)
    {
        builder.ToTable("PromptVersions", table =>
        {
            table.HasCheckConstraint("CK_PromptVersions_PromptVersion", BundleHashColumn.IsLowerHex("PromptVersion"));
            table.HasCheckConstraint("CK_PromptVersions_PromptBytes", "[PromptBytes] > 0");
        });
        builder.HasKey(p => p.Id);

        builder.Property(p => p.PromptVersion).HasMaxLength(AgentPromptVersion.PromptVersionLength).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(p => p.Role).HasMaxLength(AgentPromptVersion.RoleMaxLength).IsUnicode(false).IsRequired();
        builder.Property(p => p.FallbackModels).HasMaxLength(AgentPromptVersion.FallbackModelsMaxLength).IsUnicode(false);

        builder.HasIndex(p => p.PromptVersion).IsUnique().HasDatabaseName("UX_PromptVersions_PromptVersion");
    }
}

internal static class ToolColumns
{
    // The ledger's type and collation for the same key (AuditEntryConfiguration), so (ConversationId, ToolUseId) compares by
    // code point here exactly as it does there.
    public static void ToolUseId(PropertyBuilder<string> property) =>
        property.HasMaxLength(AuditEntry.ToolUseIdMaxLength).IsUnicode(false).UseCollation(Collations.Binary).IsRequired();

    // The Messages API's pattern for tool_use.id and tool names: ^[a-zA-Z0-9_-]+$.
    public static string IsApiIdentifier(string column) =>
        $"[{column}] <> '' AND [{column}] NOT LIKE '%[^A-Za-z0-9_-]%' COLLATE {Collations.Binary}";
}
