using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Users;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        // The five app roles as flags; any other bit would be a role nobody can hold.
        builder.ToTable("Users", table => table.HasCheckConstraint("CK_Users_RolesAtLastSignIn", "[RolesAtLastSignIn] BETWEEN 0 AND 31"));

        builder.HasKey(u => u.Id);

        builder.Property(u => u.Version).IsConcurrencyToken();

        // The sign-in's idempotency key: one row per Entra account, however many sign-ins race.
        builder.HasIndex(u => u.ObjectId)
            .IsUnique()
            .HasDatabaseName("UX_Users_ObjectId");
    }
}
