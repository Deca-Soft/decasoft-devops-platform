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

        // No index on ResourceUri yet: nvarchar(2048) is over the 1700-byte nonclustered key limit
        // (https://learn.microsoft.com/sql/sql-server/maximum-capacity-specifications-for-sql-server).
        // When a "changes per resource" grid exists, index a persisted hash column of the URI instead.
    }
}
