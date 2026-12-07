using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Projects;

internal sealed class ProjectConfiguration : IEntityTypeConfiguration<Project>
{
    public void Configure(EntityTypeBuilder<Project> builder)
    {
        builder.ToTable("Projects", table => table.IsTemporal(history => history.UseHistoryTable("ProjectsHistory")));
        builder.HasKey(p => p.Id);

        builder.Property(p => p.Key).HasMaxLength(Project.KeyMaxLength).IsRequired();
        builder.Property(p => p.Name).HasMaxLength(Project.NameMaxLength).IsRequired();
        builder.Property(p => p.NameKey).HasMaxLength(Project.NameMaxLength).UseCollation(Collations.Binary).IsRequired();
        builder.Property(p => p.Version).IsConcurrencyToken();

        builder.HasIndex(p => p.CreationKey).IsUnique().HasDatabaseName("UX_Projects_CreationKey");
        builder.HasIndex(p => p.Key).IsUnique().HasDatabaseName("UX_Projects_Key");
        builder.HasIndex(p => p.NameKey).IsUnique().HasDatabaseName("UX_Projects_NameKey");

        builder.HasOne<User>().WithMany().HasForeignKey(p => p.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(p => p.ModifiedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ProjectEnvironmentConfiguration : IEntityTypeConfiguration<ProjectEnvironment>
{
    public void Configure(EntityTypeBuilder<ProjectEnvironment> builder)
    {
        builder.ToTable("Environments", table =>
        {
            table.IsTemporal(history => history.UseHistoryTable("EnvironmentsHistory"));
            table.HasCheckConstraint("CK_Environments_Kind", EnumColumn.IsOneOf<EnvironmentKind>("Kind"));
            // A Prod environment is production whatever wrote the row (docs/23 §5).
            table.HasCheckConstraint("CK_Environments_ProdIsProduction", $"[Kind] COLLATE {Collations.Binary} <> N'{EnvironmentKind.Prod}' OR [IsProduction] = 1");
        });
        builder.HasKey(e => e.Id);

        builder.Property(e => e.Name).HasMaxLength(ProjectEnvironment.NameMaxLength).IsRequired();
        builder.Property(e => e.ResourceGroup).HasMaxLength(ProjectEnvironment.ResourceGroupMaxLength).IsRequired();
        builder.Property(e => e.ResourceGroupKey).HasMaxLength(ProjectEnvironment.ResourceGroupMaxLength).UseCollation(Collations.Binary).IsRequired();
        builder.Property(e => e.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(e => e.Version).IsConcurrencyToken();

        builder.HasIndex(e => e.CreationKey).IsUnique().HasDatabaseName("UX_Environments_CreationKey");
        builder.HasAlternateKey(e => new { e.Id, e.ProjectId }).HasName("AK_Environments_Id_ProjectId");

        // A group may be shared by several projects (DOP-85), once per project by the normalized key.
        builder.HasIndex(e => new { e.ProjectId, e.SubscriptionId, e.ResourceGroupKey }).IsUnique().HasDatabaseName("UX_Environments_ProjectId_SubscriptionId_ResourceGroupKey");
        // The seek of every inventory visibility check.
        builder.HasIndex(e => new { e.SubscriptionId, e.ResourceGroupKey }).HasDatabaseName("IX_Environments_SubscriptionId_ResourceGroupKey");
        // Kept on purpose (DOP-85): EF would otherwise drop the foreign key's own index, covered by the unique one above.
        builder.HasIndex(e => e.ProjectId).HasDatabaseName("IX_Environments_ProjectId");

        builder.HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.ModifiedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ProjectMemberConfiguration : IEntityTypeConfiguration<ProjectMember>
{
    public void Configure(EntityTypeBuilder<ProjectMember> builder)
    {
        builder.ToTable("ProjectMembers", table => table.IsTemporal(history => history.UseHistoryTable("ProjectMembersHistory")));
        builder.HasKey(m => m.Id);

        builder.Property(m => m.DisplayName).HasMaxLength(ProjectMember.DisplayNameMaxLength);
        builder.Property(m => m.Email).HasMaxLength(ProjectMember.EmailMaxLength);
        builder.Property(m => m.Version).IsConcurrencyToken();

        builder.HasIndex(m => m.CreationKey).IsUnique().HasDatabaseName("UX_ProjectMembers_CreationKey");
        builder.HasIndex(m => new { m.ProjectId, m.MemberObjectId }).IsUnique().HasDatabaseName("UX_ProjectMembers_ProjectId_MemberObjectId");

        builder.HasOne<Project>().WithMany().HasForeignKey(m => m.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(m => m.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(m => m.ModifiedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
