using Decasoft.DevOpsPlatform.Domain.Settings;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Settings;

internal sealed class PlatformSettingConfiguration : IEntityTypeConfiguration<PlatformSetting>
{
    public void Configure(EntityTypeBuilder<PlatformSetting> builder)
    {
        builder.ToTable("PlatformSettings", table =>
        {
            table.IsTemporal(history => history.UseHistoryTable("PlatformSettingsHistory"));
            table.HasCheckConstraint("CK_PlatformSettings_Name", $"LEN([Name]) > 0 AND [Name] NOT LIKE '%[^a-z0-9._]%' COLLATE {Collations.Binary}");
            // VALUE: a scalar such as true is a JSON document too (learn.microsoft.com/sql/t-sql/functions/isjson-transact-sql).
            table.HasCheckConstraint("CK_PlatformSettings_ValueJson", "ISJSON([ValueJson], VALUE) = 1");
        });
        builder.HasKey(s => s.Id);

        builder.Property(s => s.Name).HasMaxLength(PlatformSetting.NameMaxLength).IsUnicode(false).UseCollation(Collations.Binary).IsRequired();
        builder.Property(s => s.ValueJson).HasMaxLength(PlatformSetting.ValueMaxLength).IsRequired();
        builder.Property(s => s.Version).IsConcurrencyToken();

        // One row per setting: two first changes at once can't both insert.
        builder.HasIndex(s => s.Name).IsUnique().HasDatabaseName("UX_PlatformSettings_Name");

        builder.HasOne<User>().WithMany().HasForeignKey(s => s.ChangedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
