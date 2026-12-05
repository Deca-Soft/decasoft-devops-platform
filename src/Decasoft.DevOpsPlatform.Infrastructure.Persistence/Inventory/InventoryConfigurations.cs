using Decasoft.DevOpsPlatform.Domain.Inventory;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Inventory;

internal sealed class InventoryItemConfiguration : IEntityTypeConfiguration<InventoryItem>
{
    public void Configure(EntityTypeBuilder<InventoryItem> builder)
    {
        builder.ToTable("InventoryItems");

        // int IDENTITY(1,1), clustered (docs/17, Database).
        builder.HasKey(i => i.Id);

        builder.Property(i => i.ResourceId).HasMaxLength(InventoryItem.ResourceIdMaxLength).IsRequired();
        builder.Property(i => i.ResourceIdHash).HasMaxLength(InventoryItem.ResourceIdHashLength).IsFixedLength().IsRequired();
        builder.Property(i => i.ResourceGroup).HasMaxLength(InventoryItem.ResourceGroupMaxLength).IsRequired();
        builder.Property(i => i.Name).HasMaxLength(InventoryItem.NameMaxLength).IsRequired();
        builder.Property(i => i.Type).HasMaxLength(InventoryItem.TypeMaxLength).IsRequired();
        builder.Property(i => i.Location).HasMaxLength(InventoryItem.LocationMaxLength).IsRequired();
        builder.Property(i => i.TagsJson).IsRequired();

        // One row per Azure resource: the sync upserts by this key, so a repeated page or run is a no-op.
        // The ID itself (up to 2048 characters) is over the 1700-byte index key limit, hence the hash.
        builder.HasIndex(i => i.ResourceIdHash)
            .IsUnique()
            .HasDatabaseName("UX_InventoryItems_ResourceIdHash");

        // One index per grid sort (sort column, then Id), docs/17 "Indexes".
        builder.HasIndex(i => new { i.Name, i.Id }).HasDatabaseName("IX_InventoryItems_Name_Id");
        builder.HasIndex(i => new { i.ResourceGroup, i.Id }).HasDatabaseName("IX_InventoryItems_ResourceGroup_Id");
        builder.HasIndex(i => new { i.Type, i.Id }).HasDatabaseName("IX_InventoryItems_Type_Id");
        builder.HasIndex(i => new { i.LastSeenAtUtc, i.Id }).HasDatabaseName("IX_InventoryItems_LastSeenAtUtc_Id");

        // The page's usual shape: filter by resource group or type, sorted by name (equality column first).
        builder.HasIndex(i => new { i.ResourceGroup, i.Name, i.Id }).HasDatabaseName("IX_InventoryItems_ResourceGroup_Name_Id");
        builder.HasIndex(i => new { i.Type, i.Name, i.Id }).HasDatabaseName("IX_InventoryItems_Type_Name_Id");

        // The "delete what the completed scan did not see" query of one resource group.
        builder.HasIndex(i => new { i.SubscriptionId, i.ResourceGroup, i.LastScanId })
            .HasDatabaseName("IX_InventoryItems_SubscriptionId_ResourceGroup_LastScanId");
    }
}

internal sealed class InventoryScanConfiguration : IEntityTypeConfiguration<InventoryScan>
{
    public void Configure(EntityTypeBuilder<InventoryScan> builder)
    {
        builder.ToTable("InventoryScans");
        builder.HasKey(s => s.Id);

        builder.Property(s => s.ResourceGroup).HasMaxLength(InventoryScan.ResourceGroupMaxLength).IsRequired();

        // Stored as text so the table reads without the enum's source (docs/20).
        builder.Property(s => s.Status).HasConversion<string>().HasMaxLength(16).IsRequired();

        builder.HasIndex(s => new { s.StartedAtUtc, s.Id }).HasDatabaseName("IX_InventoryScans_StartedAtUtc_Id");
    }
}
