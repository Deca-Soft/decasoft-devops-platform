using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Requests;

internal sealed class ChangeRequestConfiguration : IEntityTypeConfiguration<ChangeRequest>
{
    public const string EnvironmentForeignKey = "FK_ChangeRequests_Environments_EnvironmentId_ProjectId";

    public void Configure(EntityTypeBuilder<ChangeRequest> builder)
    {
        builder.ToTable("ChangeRequests", table =>
        {
            table.IsTemporal(history => history.UseHistoryTable("ChangeRequestsHistory"));
            // Otherwise a creator could name someone else as the requester and then approve their own request.
            table.HasCheckConstraint("CK_ChangeRequests_RequesterIsCreator", "[RequesterUserId] = [CreatedByUserId]");
            table.HasCheckConstraint("CK_ChangeRequests_LatestBundleHash", BundleHashColumn.IsLowerHex("LatestBundleHash"));
            table.HasCheckConstraint("CK_ChangeRequests_Status", EnumColumn.IsOneOf<ChangeRequestStatus>("Status"));
            table.HasCheckConstraint("CK_ChangeRequests_Origin", EnumColumn.IsOneOf<ChangeRequestOrigin>("Origin"));
            table.HasCheckConstraint("CK_ChangeRequests_FirstApproverIsNotRequester", "[FirstApproverUserId] <> [RequesterUserId]");
            table.HasCheckConstraint("CK_ChangeRequests_FirstApproverOnlyWhileSubmitted", "[FirstApproverUserId] IS NULL OR [Status] = N'Submitted'");
        });
        builder.HasKey(r => r.Id);

        builder.Property(r => r.StackName).HasMaxLength(Domain.Deployments.StackName.MaxLength).IsRequired();
        builder.Property(r => r.StackKey).HasMaxLength(Domain.Deployments.StackName.MaxLength).UseCollation(Collations.Binary).IsRequired();
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(r => r.Origin).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(r => r.LatestBundleHash).HasMaxLength(ChangeRequestVersion.BundleHashLength).IsFixedLength().IsUnicode(false);
        builder.Property(r => r.Version).IsConcurrencyToken();

        builder.HasIndex(r => r.CreationKey).IsUnique().HasDatabaseName("UX_ChangeRequests_CreationKey");
        builder.HasIndex(r => new { r.ProjectId, r.Id }).HasDatabaseName("IX_ChangeRequests_ProjectId_Id");
        builder.HasIndex(r => new { r.Status, r.Id }).HasDatabaseName("IX_ChangeRequests_Status_Id");
        builder.HasIndex(r => new { r.RequesterUserId, r.Id }).HasDatabaseName("IX_ChangeRequests_RequesterUserId_Id");
        builder.HasIndex(r => new { r.Status, r.ModifiedAtUtc, r.Id }).HasDatabaseName("IX_ChangeRequests_Status_ModifiedAtUtc_Id");

        // The open-stack index below is filtered, so it serves neither the environment's foreign key nor a check across statuses.
        builder.HasIndex(r => new { r.EnvironmentId, r.ProjectId }).HasDatabaseName("IX_ChangeRequests_EnvironmentId_ProjectId");

        // One open request per stack (docs/18 #12). Any session writing the table needs QUOTED_IDENTIFIER ON, as SqlClient sets it.
        builder.HasIndex(r => new { r.EnvironmentId, r.StackKey })
            .IsUnique()
            .HasFilter($"[Status] IN ({string.Join(", ", ChangeRequest.OpenStatuses.Select(s => $"N'{s}'"))})")
            .HasDatabaseName("UX_ChangeRequests_EnvironmentId_StackKey_Open");

        // The runs of a stack across its requests, whatever their status (DOP-192: what was run on a stack after a given run).
        builder.HasIndex(r => new { r.EnvironmentId, r.StackKey, r.Id }).HasDatabaseName("IX_ChangeRequests_EnvironmentId_StackKey_Id");

        // The target of the decisions' foreign key: a decision's copy of the requester is the request's requester.
        builder.HasAlternateKey(r => new { r.Id, r.RequesterUserId }).HasName("AK_ChangeRequests_Id_RequesterUserId");

        builder.HasMany(r => r.Versions).WithOne().HasForeignKey(v => v.ChangeRequestId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(r => r.Versions).HasField("_versions");
        builder.HasMany(r => r.Decisions).WithOne()
            .HasForeignKey(d => new { d.ChangeRequestId, d.RequesterUserId })
            .HasPrincipalKey(r => new { r.Id, r.RequesterUserId })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(r => r.Decisions).HasField("_decisions");
        builder.HasMany(r => r.Runs).WithOne().HasForeignKey(run => run.ChangeRequestId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(r => r.Runs).HasField("_runs");

        builder.HasOne<Project>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Restrict);
        // Through the pair, so a request can't name one project and another project's environment.
        builder.HasOne<ProjectEnvironment>().WithMany()
            .HasForeignKey(r => new { r.EnvironmentId, r.ProjectId })
            .HasPrincipalKey(e => new { e.Id, e.ProjectId })
            .HasConstraintName(EnvironmentForeignKey)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.RequesterUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.FirstApproverUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.ModifiedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ChangeRequestVersionConfiguration : IEntityTypeConfiguration<ChangeRequestVersion>
{
    public void Configure(EntityTypeBuilder<ChangeRequestVersion> builder)
    {
        builder.ToTable("ChangeRequestVersions", table => table.HasCheckConstraint("CK_ChangeRequestVersions_BundleHash", BundleHashColumn.IsLowerHex("BundleHash")));
        builder.HasKey(v => v.Id);

        builder.Property(v => v.BundleHash).HasMaxLength(ChangeRequestVersion.BundleHashLength).IsFixedLength().IsUnicode(false).IsRequired();

        builder.HasIndex(v => v.CreationKey).IsUnique().HasDatabaseName("UX_ChangeRequestVersions_CreationKey");
        builder.HasIndex(v => new { v.ChangeRequestId, v.Number }).IsUnique().HasDatabaseName("UX_ChangeRequestVersions_ChangeRequestId_Number");

        // The target of the decisions' foreign key: a decision names a version the request has, with that version's hash.
        builder.HasAlternateKey(v => new { v.ChangeRequestId, v.Number, v.BundleHash }).HasName("AK_ChangeRequestVersions_ChangeRequestId_Number_BundleHash");

        builder.HasMany(v => v.Parameters).WithOne().HasForeignKey(p => p.ChangeRequestVersionId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(v => v.Parameters).HasField("_parameters");

        builder.HasOne<User>().WithMany().HasForeignKey(v => v.AuthorUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ChangeRequestParameterConfiguration : IEntityTypeConfiguration<ChangeRequestParameter>
{
    public void Configure(EntityTypeBuilder<ChangeRequestParameter> builder)
    {
        builder.ToTable("ChangeRequestParameters", table => table.HasCheckConstraint("CK_ChangeRequestParameters_Provenance", EnumColumn.IsOneOf<ParameterProvenance>("Provenance")));
        builder.HasKey(p => p.Id);

        builder.Property(p => p.Name).HasMaxLength(ChangeRequestParameter.NameMaxLength).UseCollation(Collations.Binary).IsRequired();
        builder.Property(p => p.Provenance).HasConversion<string>().HasMaxLength(32).IsRequired();

        builder.HasIndex(p => new { p.ChangeRequestVersionId, p.Name }).IsUnique().HasDatabaseName("UX_ChangeRequestParameters_ChangeRequestVersionId_Name");
    }
}

/// <summary>The table is an append-only ledger created with raw SQL in its migration; EF has no ledger API (docs/20 §1).</summary>
internal sealed class ChangeRequestDecisionConfiguration : IEntityTypeConfiguration<ChangeRequestDecision>
{
    public void Configure(EntityTypeBuilder<ChangeRequestDecision> builder)
    {
        builder.ToTable("ChangeRequestDecisions", table =>
        {
            // The requester never decides on their own request, whatever wrote the row (docs/18 #14): a constraint, not a trigger.
            table.HasCheckConstraint("CK_ChangeRequestDecisions_ApproverIsNotRequester", "[ApproverUserId] <> [RequesterUserId]");
            table.HasCheckConstraint("CK_ChangeRequestDecisions_BundleHash", BundleHashColumn.IsLowerHex("BundleHash"));
            table.HasCheckConstraint("CK_ChangeRequestDecisions_Outcome", EnumColumn.IsOneOf<ChangeRequestOutcome>("Outcome"));
        });
        builder.HasKey(d => d.Id);

        builder.Property(d => d.Outcome).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(d => d.BundleHash).HasMaxLength(ChangeRequestVersion.BundleHashLength).IsFixedLength().IsUnicode(false).IsRequired();

        builder.HasIndex(d => d.CreationKey).IsUnique().HasDatabaseName("UX_ChangeRequestDecisions_CreationKey");

        // An approver decides once per version, so two production approvals are two people (docs/08-review X2).
        builder.HasIndex(d => new { d.ChangeRequestId, d.VersionNumber, d.ApproverUserId }).IsUnique().HasDatabaseName("UX_ChangeRequestDecisions_ChangeRequestId_VersionNumber_ApproverUserId");

        builder.HasOne<ChangeRequestVersion>().WithMany()
            .HasForeignKey(d => new { d.ChangeRequestId, d.VersionNumber, d.BundleHash })
            .HasPrincipalKey(v => new { v.ChangeRequestId, v.Number, v.BundleHash })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(d => d.ApproverUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ChangeRequestRunConfiguration : IEntityTypeConfiguration<ChangeRequestRun>
{
    public void Configure(EntityTypeBuilder<ChangeRequestRun> builder)
    {
        builder.ToTable("ChangeRequestRuns", table =>
        {
            table.HasCheckConstraint("CK_ChangeRequestRuns_Attempt", $"[Attempt] BETWEEN 1 AND {ChangeRequestRun.MaxAttemptsPerVersion}");
            table.HasCheckConstraint("CK_ChangeRequestRuns_BundleHash", BundleHashColumn.IsLowerHex("BundleHash"));
            table.HasCheckConstraint("CK_ChangeRequestRuns_Kind", "([MarkedAtUtc] IS NULL AND [Kind] IS NULL) OR ([MarkedAtUtc] IS NOT NULL AND [Kind] IN (1, 2))");
            // An attempt a Retry added is not run yet: who marked it and when come together.
            table.HasCheckConstraint(
                "CK_ChangeRequestRuns_Marked", "([MarkedByUserId] IS NULL AND [MarkedAtUtc] IS NULL) OR ([MarkedByUserId] IS NOT NULL AND [MarkedAtUtc] IS NOT NULL)");
        });
        builder.HasKey(r => r.Id);

        builder.Property(r => r.BundleHash).HasMaxLength(ChangeRequestVersion.BundleHashLength).IsFixedLength().IsUnicode(false).IsRequired();
        // Every run before DOP-170 was marked by hand.

        builder.HasIndex(r => r.CreationKey).IsUnique().HasDatabaseName("UX_ChangeRequestRuns_CreationKey");
        builder.HasIndex(r => new { r.ChangeRequestId, r.VersionNumber, r.Attempt }).IsUnique().HasDatabaseName("UX_ChangeRequestRuns_ChangeRequestId_VersionNumber_Attempt");

        // A run names a version the request has, with that version's hash, as a decision does.
        builder.HasOne<ChangeRequestVersion>().WithMany()
            .HasForeignKey(r => new { r.ChangeRequestId, r.VersionNumber, r.BundleHash })
            .HasPrincipalKey(v => new { v.ChangeRequestId, v.Number, v.BundleHash })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.MarkedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal static class BundleHashColumn
{
    // The hash columns compare case-insensitively: only lower-case hex keeps an upper-cased copy from matching a stored hash.
    public static string IsLowerHex(string column) => $"[{column}] NOT LIKE '%[^0-9a-f]%' COLLATE {Collations.Binary}";
}
