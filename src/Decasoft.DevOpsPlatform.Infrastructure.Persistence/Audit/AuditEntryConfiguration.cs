using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence.Conversations;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence.Requests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Audit;

/// <summary>The table is an append-only ledger created with raw SQL in its migration; EF has no ledger API (docs/20 §1).</summary>
internal sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        builder.ToTable("AuditEntries", table =>
        {
            table.HasCheckConstraint("CK_AuditEntries_BundleHash", BundleHashColumn.IsLowerHex("BundleHash"));
            // The unique index treats NULLs as equal, so a tool-call key missing either part would not name one tool call.
            table.HasCheckConstraint("CK_AuditEntries_ToolUseKey", "[ToolUseId] IS NULL OR ([ConversationId] IS NOT NULL AND [AgentTurnAttempt] IS NOT NULL)");
            table.HasCheckConstraint("CK_AuditEntries_ToolUseId", ToolColumns.IsApiIdentifier("ToolUseId"));
            table.HasCheckConstraint("CK_AuditEntries_ToolName", ToolColumns.IsApiIdentifier("ToolName"));
            table.HasCheckConstraint("CK_AuditEntries_OutcomeCode", $"[OutcomeCode] NOT LIKE '%[^a-z0-9._]%' COLLATE {Collations.Binary}");
            table.HasCheckConstraint("CK_AuditEntries_ReviewerPromptVersion", BundleHashColumn.IsLowerHex("ReviewerPromptVersion"));
        });
        builder.HasKey(a => a.Id);

        builder.Property(a => a.Action).HasMaxLength(AuditEntry.ActionMaxLength).IsRequired();
        builder.Property(a => a.RemovalGuard).HasConversion<string>().HasMaxLength(32);
        builder.Property(a => a.ResourceGroup).HasMaxLength(InventoryItem.ResourceGroupMaxLength);
        builder.Property(a => a.Subject).HasConversion<string>().HasMaxLength(16);
        builder.Property(a => a.RemovalHash).HasMaxLength(InventoryRemovalRefusal.RemovalHashLength).IsFixedLength();
        builder.Property(a => a.BundleHash).HasMaxLength(ChangeRequestVersion.BundleHashLength).IsFixedLength().IsUnicode(false);
        builder.Property(a => a.ToolUseId).HasMaxLength(AuditEntry.ToolUseIdMaxLength).IsUnicode(false).UseCollation(Collations.Binary);
        builder.Property(a => a.ToolName).HasMaxLength(AuditEntry.ToolNameMaxLength).IsUnicode(false);
        builder.Property(a => a.ArgumentsSha256).HasMaxLength(AuditEntry.Sha256Length).IsFixedLength();
        builder.Property(a => a.ResultSha256).HasMaxLength(AuditEntry.Sha256Length).IsFixedLength();
        builder.Property(a => a.OutcomeCode).HasMaxLength(AuditEntry.OutcomeCodeMaxLength).IsUnicode(false);
        builder.Property(a => a.ReviewerPromptVersion).HasMaxLength(AgentPromptVersion.PromptVersionLength).IsFixedLength().IsUnicode(false);
        builder.Property(a => a.ReviewOutcome).HasMaxLength(32);

        builder.HasIndex(a => a.CreationKey)
            .IsUnique()
            .HasDatabaseName("UX_AuditEntries_CreationKey");
        builder.HasIndex(a => new { a.OccurredAtUtc, a.Id }).HasDatabaseName("IX_AuditEntries_OccurredAtUtc_Id");
        // A request's history in order; filtered, so the other entries cost it nothing.
        builder.HasIndex(a => new { a.ChangeRequestId, a.Id })
            .HasFilter("[ChangeRequestId] IS NOT NULL")
            .HasDatabaseName("IX_AuditEntries_ChangeRequestId_Id");
        // A tool call's natural key (docs/23 §7); entries without a tool-use id, review steps included, rely on CreationKey only.
        builder.HasIndex(a => new { a.ConversationId, a.ToolUseId, a.Action, a.AgentTurnAttempt })
            .IsUnique()
            .HasFilter("[ToolUseId] IS NOT NULL")
            .HasDatabaseName("UX_AuditEntries_ConversationId_ToolUseId_Action_AgentTurnAttempt");

        builder.HasOne<User>().WithMany().HasForeignKey(a => a.ActorUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
