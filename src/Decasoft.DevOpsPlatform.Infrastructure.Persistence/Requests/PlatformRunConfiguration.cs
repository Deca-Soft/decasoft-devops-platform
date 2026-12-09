using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Requests;

internal sealed class PlatformRunConfiguration : IEntityTypeConfiguration<PlatformRun>
{
    public const string OpenPerRequestIndex = "UX_PlatformRuns_OpenPerRequest";

    private static readonly string OpenFilter = $"[Status] IN (N'{nameof(PlatformRunStatus.Queued)}', N'{nameof(PlatformRunStatus.Running)}')";

    public void Configure(EntityTypeBuilder<PlatformRun> builder)
    {
        builder.ToTable("PlatformRuns", table =>
        {
            table.HasCheckConstraint("CK_PlatformRuns_Status", EnumColumn.IsOneOf<PlatformRunStatus>("Status"));
            table.HasCheckConstraint("CK_PlatformRuns_BundleHash", BundleHashColumn.IsLowerHex("BundleHash"));
            table.HasCheckConstraint("CK_PlatformRuns_Outcome", $"[Outcome] NOT LIKE '%[^a-z0-9._]%' COLLATE {Collations.Binary}");
            // Codes only: no space or punctuation of a sentence fits, so Azure's message text can't be stored here by any writer.
            table.HasCheckConstraint("CK_PlatformRuns_AzureErrorCode", $"[AzureErrorCode] NOT LIKE '%[^A-Za-z0-9._:-]%' COLLATE {Collations.Binary}");
            table.HasCheckConstraint(
                "CK_PlatformRuns_Ended", "([Status] IN (N'Queued', N'Running') AND [Outcome] IS NULL) OR ([Status] IN (N'Finished', N'NotFinished') AND [Outcome] IS NOT NULL)");
        });
        builder.HasKey(r => r.Id);

        builder.Property(r => r.BundleHash).HasMaxLength(ChangeRequestVersion.BundleHashLength).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(r => r.Outcome).HasMaxLength(PlatformRun.OutcomeMaxLength).IsUnicode(false);
        builder.Property(r => r.AzureErrorCode).HasMaxLength(Domain.Previews.PreviewRun.AzureErrorCodeMaxLength).IsUnicode(false);
        builder.Property(r => r.Version).IsConcurrencyToken();

        builder.HasIndex(r => r.CreationKey).IsUnique().HasDatabaseName("UX_PlatformRuns_CreationKey");
        builder.HasIndex(r => r.ClaimKey).IsUnique().HasFilter("[ClaimKey] IS NOT NULL").HasDatabaseName("UX_PlatformRuns_ClaimKey");
        builder.HasIndex(r => new { r.ChangeRequestId, r.Id }).HasDatabaseName("IX_PlatformRuns_ChangeRequestId_Id");

        // Only the few open rows, which the job takes oldest first. Any session writing the table needs QUOTED_IDENTIFIER ON.
        builder.HasIndex(r => r.Id)
            .IncludeProperties(r => new { r.Status, r.ExpiresAtUtc })
            .HasFilter(OpenFilter)
            .HasDatabaseName("IX_PlatformRuns_Open");

        builder.HasIndex(r => r.ChangeRequestId)
            .IsUnique()
            .HasFilter(OpenFilter)
            .HasDatabaseName(OpenPerRequestIndex);

        builder.HasOne<ChangeRequestRun>().WithMany()
            .HasForeignKey(r => new { r.ChangeRequestId, r.VersionNumber, r.Attempt, r.BundleHash })
            .HasPrincipalKey(r => new { r.ChangeRequestId, r.VersionNumber, r.Attempt, r.BundleHash })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.RequestedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
