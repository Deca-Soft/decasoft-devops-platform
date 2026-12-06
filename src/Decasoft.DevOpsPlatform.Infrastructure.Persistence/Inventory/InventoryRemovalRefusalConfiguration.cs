using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Inventory;

internal sealed class InventoryRemovalRefusalConfiguration : IEntityTypeConfiguration<InventoryRemovalRefusal>
{
    public void Configure(EntityTypeBuilder<InventoryRemovalRefusal> builder)
    {
        builder.ToTable("InventoryRemovalRefusals");
        builder.HasKey(r => r.Id);

        builder.Property(r => r.Version).IsConcurrencyToken();

        // Stored as text so the table reads without the enum's source (docs/20).
        builder.Property(r => r.Guard).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(r => r.Reason).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(r => r.RemovalHash).HasMaxLength(InventoryRemovalRefusal.RemovalHashLength).IsFixedLength();
        builder.Property(r => r.ResourceGroup).HasMaxLength(InventoryItem.ResourceGroupMaxLength);
        builder.Property(r => r.ResourceGroupKey).HasMaxLength(InventoryItem.ResourceGroupMaxLength).UseCollation(Collations.Binary);

        builder.HasIndex(r => r.CreationKey)
            .IsUnique()
            .HasDatabaseName("UX_InventoryRemovalRefusals_CreationKey");

        // One row per target. Unfiltered, so the unconfigured groups' row, with both columns NULL, is unique too.
        builder.HasIndex(r => new { r.Guard, r.SubscriptionId, r.ResourceGroupKey })
            .IsUnique()
            .HasFilter(null)
            .HasDatabaseName("UX_InventoryRemovalRefusals_Target");

        builder.HasOne<User>().WithMany().HasForeignKey(r => r.ApprovedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
