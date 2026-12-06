using Decasoft.DevOpsPlatform.Domain.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Jobs;

internal sealed class JobLeaseConfiguration : IEntityTypeConfiguration<JobLease>
{
    public void Configure(EntityTypeBuilder<JobLease> builder)
    {
        builder.ToTable("JobLeases");
        builder.HasKey(l => l.Id);

        builder.Property(l => l.Name).HasMaxLength(JobLease.NameMaxLength).IsRequired();
        builder.Property(l => l.Version).IsConcurrencyToken();

        // One row per job: two processes inserting the first lease at once can't both succeed.
        builder.HasIndex(l => l.Name)
            .IsUnique()
            .HasDatabaseName("UX_JobLeases_Name");
    }
}
