using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence.Requests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Verifications;

internal sealed class RunVerificationConfiguration : IEntityTypeConfiguration<RunVerification>
{
    public const string OpenPerRequestIndex = "UX_RunVerifications_OpenPerRequest";

    private static readonly string OpenFilter = $"[Status] IN (N'{nameof(VerificationStatus.Queued)}', N'{nameof(VerificationStatus.Running)}')";

    public void Configure(EntityTypeBuilder<RunVerification> builder)
    {
        builder.ToTable("RunVerifications", table =>
        {
            table.HasCheckConstraint("CK_RunVerifications_Status", EnumColumn.IsOneOf<VerificationStatus>("Status"));
            table.HasCheckConstraint("CK_RunVerifications_BundleHash", BundleHashColumn.IsLowerHex("BundleHash"));
            // Codes only: no space or punctuation of a sentence fits, so Azure's message text can't be stored here by any writer.
            table.HasCheckConstraint("CK_RunVerifications_AzureErrorCode", $"[AzureErrorCode] NOT LIKE '%[^A-Za-z0-9._:-]%' COLLATE {Collations.Binary}");
            table.HasCheckConstraint("CK_RunVerifications_StackProvisioningState", $"[StackProvisioningState] NOT LIKE '%[^A-Za-z0-9._:-]%' COLLATE {Collations.Binary}");
            table.HasCheckConstraint("CK_RunVerifications_FailureCode", $"[FailureCode] NOT LIKE '%[^a-z0-9._]%' COLLATE {Collations.Binary}");
            table.HasCheckConstraint("CK_RunVerifications_TemplateHashCheck", $"[TemplateHashCheck] NOT LIKE '%[^a-z0-9._]%' COLLATE {Collations.Binary}");
        });
        builder.HasKey(v => v.Id);

        builder.Property(v => v.BundleHash).HasMaxLength(ChangeRequestVersion.BundleHashLength).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(v => v.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(v => v.FailureCode).HasMaxLength(RunVerification.FailureCodeMaxLength).IsUnicode(false);
        builder.Property(v => v.AzureErrorCode).HasMaxLength(RunVerification.AzureCodeMaxLength).IsUnicode(false);
        builder.Property(v => v.StackProvisioningState).HasMaxLength(RunVerification.AzureCodeMaxLength).IsUnicode(false);
        builder.Property(v => v.TemplateHashCheck).HasMaxLength(RunVerification.FailureCodeMaxLength).IsUnicode(false);
        builder.Property(v => v.Version).IsConcurrencyToken();

        builder.HasIndex(v => v.CreationKey).IsUnique().HasDatabaseName("UX_RunVerifications_CreationKey");
        builder.HasIndex(v => v.ClaimKey).IsUnique().HasFilter("[ClaimKey] IS NOT NULL").HasDatabaseName("UX_RunVerifications_ClaimKey");
        builder.HasIndex(v => new { v.ChangeRequestId, v.Id }).HasDatabaseName("IX_RunVerifications_ChangeRequestId_Id");

        // Only the few open rows, as for previews: the job finishes expired ones at each claim. Any session writing the table
        // needs QUOTED_IDENTIFIER ON, as SqlClient sets it.
        builder.HasIndex(v => v.Id)
            .IncludeProperties(v => new { v.Status, v.ExpiresAtUtc })
            .HasFilter(OpenFilter)
            .HasDatabaseName("IX_RunVerifications_Open");

        // Verify again while one waits answers with it; expired rows count until something finishes them.
        builder.HasIndex(v => v.ChangeRequestId)
            .IsUnique()
            .HasFilter(OpenFilter)
            .HasDatabaseName(OpenPerRequestIndex);

        // A verification names a run the request has, with that run's bundle hash.
        builder.HasOne<ChangeRequestRun>().WithMany()
            .HasForeignKey(v => new { v.ChangeRequestId, v.VersionNumber, v.Attempt, v.BundleHash })
            .HasPrincipalKey(r => new { r.ChangeRequestId, r.VersionNumber, r.Attempt, r.BundleHash })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(v => v.RequestedByUserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(v => v.Changes).WithOne().HasForeignKey(c => c.RunVerificationId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(v => v.Changes).HasField("_changes");
        builder.HasMany(v => v.StackResources).WithOne().HasForeignKey(r => r.RunVerificationId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(v => v.StackResources).HasField("_stackResources");
    }
}

internal sealed class RunVerificationChangeConfiguration : IEntityTypeConfiguration<RunVerificationChange>
{
    public void Configure(EntityTypeBuilder<RunVerificationChange> builder)
    {
        builder.ToTable("RunVerificationChanges", table =>
        {
            table.HasCheckConstraint("CK_RunVerificationChanges_Kind", EnumColumn.IsOneOf<PreviewChangeKind>("Kind"));
            table.HasCheckConstraint("CK_RunVerificationChanges_PropertyChange", EnumColumn.IsOneOf<PropertyChangeKind>("PropertyChange"));
            table.HasCheckConstraint("CK_RunVerificationChanges_Property", "([PropertyPath] IS NULL AND [PropertyChange] IS NULL) OR ([PropertyPath] IS NOT NULL AND [PropertyChange] IS NOT NULL)");
        });
        builder.HasKey(c => c.Id);

        builder.Property(c => c.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(c => c.ResourceId).HasMaxLength(RunVerification.ResourceIdMaxLength).IsRequired();
        builder.Property(c => c.PropertyPath).HasMaxLength(RunVerification.PropertyPathMaxLength);
        builder.Property(c => c.PropertyChange).HasConversion<string>().HasMaxLength(16);

        builder.HasIndex(c => new { c.RunVerificationId, c.Id }).HasDatabaseName("IX_RunVerificationChanges_RunVerificationId_Id");
    }
}

internal sealed class RunVerificationStackResourceConfiguration : IEntityTypeConfiguration<RunVerificationStackResource>
{
    public void Configure(EntityTypeBuilder<RunVerificationStackResource> builder)
    {
        builder.ToTable("RunVerificationStackResources", table =>
        {
            table.HasCheckConstraint("CK_RunVerificationStackResources_State", EnumColumn.IsOneOf<StackResourceState>("State"));
            table.HasCheckConstraint("CK_RunVerificationStackResources_ErrorCode", $"[ErrorCode] NOT LIKE '%[^A-Za-z0-9._:-]%' COLLATE {Collations.Binary}");
        });
        builder.HasKey(r => r.Id);

        builder.Property(r => r.State).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(r => r.ResourceId).HasMaxLength(RunVerification.ResourceIdMaxLength).IsRequired();
        builder.Property(r => r.ErrorCode).HasMaxLength(RunVerification.AzureCodeMaxLength).IsUnicode(false);

        builder.HasIndex(r => new { r.RunVerificationId, r.Id }).HasDatabaseName("IX_RunVerificationStackResources_RunVerificationId_Id");
    }
}
