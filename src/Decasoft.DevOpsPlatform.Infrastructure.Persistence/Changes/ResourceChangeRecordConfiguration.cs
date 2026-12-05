using Decasoft.DevOpsPlatform.Domain.Changes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Changes;

internal sealed class ResourceChangeRecordConfiguration : IEntityTypeConfiguration<ResourceChangeRecord>
{
    public void Configure(EntityTypeBuilder<ResourceChangeRecord> builder)
    {
        builder.ToTable("ResourceChangeRecords");

        // int IDENTITY(1,1), clustered (docs/17, Database).
        builder.HasKey(r => r.Id);

        builder.Property(r => r.EventSource).HasMaxLength(ResourceChangeRecord.EventSourceMaxLength).IsRequired();
        builder.Property(r => r.EventId).HasMaxLength(ResourceChangeRecord.EventIdMaxLength).IsRequired();
        builder.Property(r => r.EventType).HasMaxLength(ResourceChangeRecord.EventTypeMaxLength).IsRequired();
        builder.Property(r => r.OperationName).HasMaxLength(ResourceChangeRecord.OperationNameMaxLength).IsRequired();
        builder.Property(r => r.ResourceUri).HasMaxLength(ResourceChangeRecord.ResourceUriMaxLength).IsRequired();
        builder.Property(r => r.Status).HasMaxLength(ResourceChangeRecord.StatusMaxLength).IsRequired();
        builder.Property(r => r.CallerPrincipalType).HasMaxLength(ResourceChangeRecord.PrincipalTypeMaxLength);

        // The idempotency key: one row per Event Grid event, however many times it is delivered.
        builder.HasIndex(r => new { r.EventSource, r.EventId })
            .IsUnique()
            .HasDatabaseName("UX_ResourceChangeRecords_EventSource_EventId");

        // Lists of recent changes per resource (newest first, Id last for a unique order).
        builder.HasIndex(r => new { r.ResourceUri, r.OccurredAtUtc, r.Id })
            .HasDatabaseName("IX_ResourceChangeRecords_ResourceUri_OccurredAtUtc");
    }
}
