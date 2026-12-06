using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Audit;

/// <summary>The table is an append-only ledger created with raw SQL in its migration; EF has no ledger API (docs/20 §1).</summary>
internal sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        builder.ToTable("AuditEntries");
        builder.HasKey(a => a.Id);

        builder.Property(a => a.Action).HasMaxLength(AuditEntry.ActionMaxLength).IsRequired();
        builder.Property(a => a.RemovalGuard).HasConversion<string>().HasMaxLength(32);
        builder.Property(a => a.ResourceGroup).HasMaxLength(InventoryItem.ResourceGroupMaxLength);
        builder.Property(a => a.Subject).HasConversion<string>().HasMaxLength(16);
        builder.Property(a => a.RemovalHash).HasMaxLength(InventoryRemovalRefusal.RemovalHashLength).IsFixedLength();

        builder.HasIndex(a => a.CreationKey)
            .IsUnique()
            .HasDatabaseName("UX_AuditEntries_CreationKey");
        builder.HasIndex(a => new { a.OccurredAtUtc, a.Id }).HasDatabaseName("IX_AuditEntries_OccurredAtUtc_Id");

        builder.HasOne<User>().WithMany().HasForeignKey(a => a.ActorUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
