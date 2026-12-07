using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence.Requests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Previews;

internal sealed class PreviewRunConfiguration : IEntityTypeConfiguration<PreviewRun>
{
    public const string OpenPerVersionIndex = "UX_PreviewRuns_OpenPerVersion";

    private static readonly string OpenFilter = $"[Status] IN (N'{nameof(PreviewRunStatus.Queued)}', N'{nameof(PreviewRunStatus.Running)}')";

    public void Configure(EntityTypeBuilder<PreviewRun> builder)
    {
        builder.ToTable("PreviewRuns", table =>
        {
            table.HasCheckConstraint("CK_PreviewRuns_Status", EnumColumn.IsOneOf<PreviewRunStatus>("Status"));
            table.HasCheckConstraint("CK_PreviewRuns_BundleHash", BundleHashColumn.IsLowerHex("BundleHash"));
            // Codes only: no space or punctuation of a sentence fits, so Azure's message text can't be stored here by any writer.
            table.HasCheckConstraint("CK_PreviewRuns_AzureErrorCode", $"[AzureErrorCode] NOT LIKE '%[^A-Za-z0-9._:-]%' COLLATE {Collations.Binary}");
            table.HasCheckConstraint("CK_PreviewRuns_FailureCode", $"[FailureCode] NOT LIKE '%[^a-z0-9._]%' COLLATE {Collations.Binary}");
            table.HasCheckConstraint("CK_PreviewRuns_HasDelete", "([HasDelete] = 1 AND [DeleteCount] > 0) OR ([HasDelete] = 0 AND [DeleteCount] = 0)");
        });
        builder.HasKey(r => r.Id);

        builder.Property(r => r.BundleHash).HasMaxLength(ChangeRequestVersion.BundleHashLength).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(r => r.Deployment).HasMaxLength(PreviewRun.DeploymentMaxLength).IsRequired();
        builder.Property(r => r.FailureCode).HasMaxLength(PreviewRun.FailureCodeMaxLength).IsUnicode(false);
        builder.Property(r => r.AzureErrorCode).HasMaxLength(PreviewRun.AzureErrorCodeMaxLength).IsUnicode(false);
        builder.Property(r => r.Version).IsConcurrencyToken();

        builder.HasIndex(r => r.CreationKey).IsUnique().HasDatabaseName("UX_PreviewRuns_CreationKey");
        builder.HasIndex(r => r.ClaimKey).IsUnique().HasFilter("[ClaimKey] IS NOT NULL").HasDatabaseName("UX_PreviewRuns_ClaimKey");
        builder.HasIndex(r => new { r.ChangeRequestId, r.VersionNumber, r.Id }).HasDatabaseName("IX_PreviewRuns_ChangeRequestId_VersionNumber_Id");

        // Only the few open rows: the job finishes expired ones at each claim, so claiming, finishing and counting a person's
        // open runs never scan finished runs. Any session writing the table needs QUOTED_IDENTIFIER ON, as SqlClient sets it.
        builder.HasIndex(r => r.Id)
            .IncludeProperties(r => new { r.Status, r.ExpiresAtUtc, r.RequestedByUserId })
            .HasFilter(OpenFilter)
            .HasDatabaseName("IX_PreviewRuns_Open");

        // Expired rows count too until something finishes them: the queue command finishes its version's before inserting.
        builder.HasIndex(r => new { r.ChangeRequestId, r.VersionNumber })
            .IsUnique()
            .HasFilter(OpenFilter)
            .HasDatabaseName(OpenPerVersionIndex);

        // A run names a version the request has, with that version's bundle hash.
        builder.HasOne<ChangeRequestVersion>().WithMany()
            .HasForeignKey(r => new { r.ChangeRequestId, r.VersionNumber, r.BundleHash })
            .HasPrincipalKey(v => new { v.ChangeRequestId, v.Number, v.BundleHash })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.RequestedByUserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(r => r.Changes).WithOne().HasForeignKey(c => c.PreviewRunId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(r => r.Changes).HasField("_changes");
    }
}

internal sealed class PreviewRunChangeConfiguration : IEntityTypeConfiguration<PreviewRunChange>
{
    public void Configure(EntityTypeBuilder<PreviewRunChange> builder)
    {
        builder.ToTable("PreviewRunChanges", table => table.HasCheckConstraint("CK_PreviewRunChanges_Kind", EnumColumn.IsOneOf<PreviewChangeKind>("Kind")));
        builder.HasKey(c => c.Id);

        builder.Property(c => c.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(c => c.ResourceId).HasMaxLength(PreviewRun.ResourceIdMaxLength).IsRequired();

        builder.HasIndex(c => new { c.PreviewRunId, c.Id }).HasDatabaseName("IX_PreviewRunChanges_PreviewRunId_Id");
    }
}
