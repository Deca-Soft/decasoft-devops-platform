using Decasoft.DevOpsPlatform.Domain.Inventory;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Inventory;

internal sealed class InventoryItemConfiguration : IEntityTypeConfiguration<InventoryItem>
{
    public void Configure(EntityTypeBuilder<InventoryItem> builder)
    {
        builder.ToTable("InventoryItems");

        builder.HasKey(i => i.Id);

        builder.Property(i => i.ResourceId).HasMaxLength(InventoryItem.ResourceIdMaxLength).IsRequired();
        builder.Property(i => i.ResourceIdHash).HasMaxLength(InventoryItem.ResourceIdHashLength).IsFixedLength().IsRequired();
        builder.Property(i => i.ResourceGroup).HasMaxLength(InventoryItem.ResourceGroupMaxLength).IsRequired();
        builder.Property(i => i.ResourceGroupKey).HasMaxLength(InventoryItem.ResourceGroupMaxLength).UseCollation(Collations.Binary).IsRequired();
        builder.Property(i => i.Name).HasMaxLength(InventoryItem.NameMaxLength).IsRequired();
        builder.Property(i => i.Type).HasMaxLength(InventoryItem.TypeMaxLength).IsRequired();
        builder.Property(i => i.Location).HasMaxLength(InventoryItem.LocationMaxLength).IsRequired();
        builder.Property(i => i.TagsJson).IsRequired();

        // The sync's upsert key. The ID itself (up to 2048 characters) is over the 1700-byte index key limit, hence the hash.
        builder.HasIndex(i => i.ResourceIdHash)
            .IsUnique()
            .HasDatabaseName("UX_InventoryItems_ResourceIdHash");

        builder.HasIndex(i => new { i.Name, i.Id }).HasDatabaseName("IX_InventoryItems_Name_Id");
        builder.HasIndex(i => new { i.ResourceGroup, i.Id }).HasDatabaseName("IX_InventoryItems_ResourceGroup_Id");
        builder.HasIndex(i => new { i.Type, i.Id }).HasDatabaseName("IX_InventoryItems_Type_Id");
        builder.HasIndex(i => new { i.LastSeenAtUtc, i.Id }).HasDatabaseName("IX_InventoryItems_LastSeenAtUtc_Id");

        // The page's usual shape: filter by resource group or type, sorted by name (equality column first).
        builder.HasIndex(i => new { i.ResourceGroupKey, i.Name, i.Id }).HasDatabaseName("IX_InventoryItems_ResourceGroupKey_Name_Id");
        builder.HasIndex(i => new { i.Type, i.Name, i.Id }).HasDatabaseName("IX_InventoryItems_Type_Name_Id");

        // For deleting what a completed scan did not see.
        builder.HasIndex(i => new { i.SubscriptionId, i.ResourceGroupKey, i.LastScanId })
            .HasDatabaseName("IX_InventoryItems_SubscriptionId_ResourceGroupKey_LastScanId");
    }
}

internal sealed class InventoryScanConfiguration : IEntityTypeConfiguration<InventoryScan>
{
    public void Configure(EntityTypeBuilder<InventoryScan> builder)
    {
        builder.ToTable("InventoryScans");
        builder.HasKey(s => s.Id);

        builder.Property(s => s.ResourceGroup).HasMaxLength(InventoryScan.ResourceGroupMaxLength).IsRequired();
        builder.Property(s => s.ResourceGroupKey).HasMaxLength(InventoryScan.ResourceGroupMaxLength).UseCollation(Collations.Binary).IsRequired();

        // Stored as text so the table reads without the enum's source (docs/20).
        builder.Property(s => s.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(s => s.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();

        builder.Property(s => s.FailureCode).HasMaxLength(InventoryScan.FailureCodeMaxLength);

        builder.HasIndex(s => new { s.StartedAtUtc, s.Id }).HasDatabaseName("IX_InventoryScans_StartedAtUtc_Id");
        builder.HasIndex(s => new { s.SubscriptionId, s.ResourceGroupKey, s.Id }).HasDatabaseName("IX_InventoryScans_SubscriptionId_ResourceGroupKey_Id");

        // Filtered, so the latest-per-group reads start from the few failed, running and removal records instead of
        // the whole history (DOP-61). Any session writing the table needs QUOTED_IDENTIFIER ON, as SqlClient sets it.
        builder.HasIndex(s => new { s.SubscriptionId, s.ResourceGroupKey, s.Id }, "IX_InventoryScans_NotCompleted")
            .HasFilter($"[Status] <> N'{nameof(InventoryScanStatus.Completed)}'")
            .IncludeProperties(s => new { s.ResourceGroup, s.Status, s.Kind, s.StartedAtUtc, s.FinishedAtUtc, s.ItemsSeen, s.ItemsRemoved, s.FailureCode });
        builder.HasIndex(s => s.Id, "IX_InventoryScans_RemovalsWithRows")
            .HasFilter($"[Kind] = N'{nameof(InventoryScanKind.Removal)}' AND [ItemsRemoved] > 0")
            .IncludeProperties(s => new { s.StartedAtUtc, s.SubscriptionId, s.ResourceGroup, s.ResourceGroupKey });

        builder.HasOne<InventoryRun>().WithMany().HasForeignKey(s => s.InventoryRunId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class InventoryRunConfiguration : IEntityTypeConfiguration<InventoryRun>
{
    public void Configure(EntityTypeBuilder<InventoryRun> builder)
    {
        builder.ToTable("InventoryRuns");
        builder.HasKey(r => r.Id);

        builder.Property(r => r.Version).IsConcurrencyToken();

        builder.HasIndex(r => r.CreationKey)
            .IsUnique()
            .HasDatabaseName("UX_InventoryRuns_CreationKey");
    }
}
