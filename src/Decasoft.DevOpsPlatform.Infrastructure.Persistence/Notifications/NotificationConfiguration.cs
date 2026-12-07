using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Notifications;

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.ToTable("Notifications", table =>
        {
            table.HasCheckConstraint("CK_Notifications_Type", EnumColumn.IsOneOf<NotificationType>("Type"));
            table.HasCheckConstraint("CK_Notifications_SourceKind", EnumColumn.IsOneOf<NotificationSource>("SourceKind"));
        });
        builder.HasKey(n => n.Id);

        builder.Property(n => n.Type).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(n => n.SourceKind).HasConversion<string>().HasMaxLength(16).IsRequired();

        // The idempotency key: a command or a preview's end repeated after a lost commit adds no second row.
        builder.HasIndex(n => new { n.SourceKind, n.SourceId, n.RecipientUserId, n.Type })
            .IsUnique()
            .HasDatabaseName("UX_Notifications_Source_Recipient_Type");

        builder.HasIndex(n => new { n.RecipientUserId, n.Id })
            .IncludeProperties(n => new { n.ReadAtUtc, n.Type, n.ChangeRequestId })
            .HasDatabaseName("IX_Notifications_RecipientUserId_Id");

        builder.HasIndex(n => n.ChangeRequestId).HasDatabaseName("IX_Notifications_ChangeRequestId");

        builder.HasOne<User>().WithMany().HasForeignKey(n => n.RecipientUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ChangeRequest>().WithMany().HasForeignKey(n => n.ChangeRequestId).OnDelete(DeleteBehavior.Restrict);
    }
}
