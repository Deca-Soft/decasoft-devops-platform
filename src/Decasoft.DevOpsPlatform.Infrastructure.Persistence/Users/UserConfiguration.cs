using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Users;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("Users");

        builder.HasKey(u => u.Id);

        builder.Property(u => u.Version).IsConcurrencyToken();

        // The sign-in's idempotency key: one row per Entra account, however many sign-ins race.
        builder.HasIndex(u => u.ObjectId)
            .IsUnique()
            .HasDatabaseName("UX_Users_ObjectId");
    }
}
