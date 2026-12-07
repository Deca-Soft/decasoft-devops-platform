using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence.Requests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Audit;

/// <summary>The table is an append-only ledger created with raw SQL in its migration; EF has no ledger API (docs/20 §1).</summary>
internal sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        builder.ToTable("AuditEntries", table => table.HasCheckConstraint("CK_AuditEntries_BundleHash", BundleHashColumn.IsLowerHex("BundleHash")));
        builder.HasKey(a => a.Id);

        builder.Property(a => a.Action).HasMaxLength(AuditEntry.ActionMaxLength).IsRequired();
        builder.Property(a => a.RemovalGuard).HasConversion<string>().HasMaxLength(32);
        builder.Property(a => a.ResourceGroup).HasMaxLength(InventoryItem.ResourceGroupMaxLength);
        builder.Property(a => a.Subject).HasConversion<string>().HasMaxLength(16);
        builder.Property(a => a.RemovalHash).HasMaxLength(InventoryRemovalRefusal.RemovalHashLength).IsFixedLength();
        builder.Property(a => a.BundleHash).HasMaxLength(ChangeRequestVersion.BundleHashLength).IsFixedLength().IsUnicode(false);

        builder.HasIndex(a => a.CreationKey)
            .IsUnique()
            .HasDatabaseName("UX_AuditEntries_CreationKey");
        builder.HasIndex(a => new { a.OccurredAtUtc, a.Id }).HasDatabaseName("IX_AuditEntries_OccurredAtUtc_Id");
        // A request's history in order; filtered, so the other entries cost it nothing.
        builder.HasIndex(a => new { a.ChangeRequestId, a.Id })
            .HasFilter("[ChangeRequestId] IS NOT NULL")
            .HasDatabaseName("IX_AuditEntries_ChangeRequestId_Id");

        builder.HasOne<User>().WithMany().HasForeignKey(a => a.ActorUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
