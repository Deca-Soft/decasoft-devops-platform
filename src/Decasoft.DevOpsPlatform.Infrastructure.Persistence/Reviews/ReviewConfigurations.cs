using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence.Requests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Reviews;

// The review tables follow the request's retention, not the conversation's: no foreign key to a turn or a conversation (docs/23 §4.4).
internal sealed class ReviewChainConfiguration : IEntityTypeConfiguration<ReviewChain>
{
    public void Configure(EntityTypeBuilder<ReviewChain> builder)
    {
        builder.ToTable("ReviewChains", table =>
        {
            table.HasCheckConstraint("CK_ReviewChains_Side", EnumColumn.IsOneOf<ReviewSide>("Side"));
            table.HasCheckConstraint("CK_ReviewChains_Numbers", "[RequestVersion] > 0 AND [Run] > 0");
        });
        builder.HasKey(c => c.Id);

        builder.Property(c => c.Side).HasConversion<string>().HasMaxLength(16).IsRequired();

        builder.HasIndex(c => c.CreationKey).IsUnique().HasDatabaseName("UX_ReviewChains_CreationKey");
        builder.HasIndex(c => new { c.ChangeRequestId, c.RequestVersion, c.Side, c.Run }).IsUnique().HasDatabaseName("UX_ReviewChains_ChangeRequestId_RequestVersion_Side_Run");
        builder.HasIndex(c => c.StartedByUserId).HasDatabaseName("IX_ReviewChains_StartedByUserId");

        builder.HasOne<ChangeRequest>().WithMany().HasForeignKey(c => c.ChangeRequestId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.StartedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ReviewStepStartConfiguration : IEntityTypeConfiguration<ReviewStepStart>
{
    public void Configure(EntityTypeBuilder<ReviewStepStart> builder)
    {
        builder.ToTable("ReviewStepStarts", table =>
        {
            table.HasCheckConstraint("CK_ReviewStepStarts_Step", "[Step] BETWEEN 1 AND 3");
            table.HasCheckConstraint("CK_ReviewStepStarts_ReviewerRole", EnumColumn.IsOneOf<ReviewerRole>("ReviewerRole"));
        });
        builder.HasKey(s => s.Id);

        builder.Property(s => s.ReviewerRole).HasConversion<string>().HasMaxLength(AgentTurn.ReviewerRoleMaxLength).IsUnicode(false).IsRequired();
        builder.Property(s => s.InputSha256).HasMaxLength(AuditEntry.Sha256Length).IsFixedLength().IsRequired();

        builder.HasIndex(s => new { s.ChainId, s.Step }).IsUnique().HasDatabaseName("UX_ReviewStepStarts_ChainId_Step");
        builder.HasOne<ReviewChain>().WithMany().HasForeignKey(s => s.ChainId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ReviewStepOutcomeConfiguration : IEntityTypeConfiguration<ReviewStepOutcomeRecord>
{
    public void Configure(EntityTypeBuilder<ReviewStepOutcomeRecord> builder)
    {
        builder.ToTable("ReviewStepOutcomes", table =>
        {
            table.HasCheckConstraint("CK_ReviewStepOutcomes_Step", "[Step] BETWEEN 0 AND 3");
            table.HasCheckConstraint("CK_ReviewStepOutcomes_Outcome", EnumColumn.IsOneOf<ReviewStepOutcome>("Outcome"));
            table.HasCheckConstraint("CK_ReviewStepOutcomes_ReasonCode", $"[ReasonCode] NOT LIKE '%[^a-z0-9._]%' COLLATE {Collations.Binary}");
            table.HasCheckConstraint("CK_ReviewStepOutcomes_PromptVersion", BundleHashColumn.IsLowerHex("PromptVersion"));
            table.HasCheckConstraint("CK_ReviewStepOutcomes_Counts", "[RefusedFindingCount] >= 0 AND [CutCount] >= 0");
        });
        builder.HasKey(o => o.Id);

        builder.Property(o => o.Outcome).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(o => o.ReasonCode).HasMaxLength(AgentTurn.ErrorCodeMaxLength).IsUnicode(false);
        builder.Property(o => o.PromptVersion).HasMaxLength(AgentPromptVersion.PromptVersionLength).IsFixedLength().IsUnicode(false);

        builder.HasIndex(o => new { o.ChainId, o.Step }).IsUnique().HasDatabaseName("UX_ReviewStepOutcomes_ChainId_Step");
        builder.HasOne<ReviewChain>().WithMany().HasForeignKey(o => o.ChainId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ReviewFindingConfiguration : IEntityTypeConfiguration<ReviewFinding>
{
    public void Configure(EntityTypeBuilder<ReviewFinding> builder)
    {
        builder.ToTable("ReviewFindings", table =>
        {
            table.HasCheckConstraint("CK_ReviewFindings_Step", "[Step] BETWEEN 0 AND 3");
            table.HasCheckConstraint("CK_ReviewFindings_Code", $"[Code] COLLATE {Collations.Binary} IN ({string.Join(", ", ReviewFindingCodes.All.Select(c => $"N'{c}'"))})");
            table.HasCheckConstraint("CK_ReviewFindings_Tier", EnumColumn.IsOneOf<ReviewFindingTier>("Tier"));
            table.HasCheckConstraint("CK_ReviewFindings_Dispute", "[DisputesFindingId] IS NULL OR [Step] = 3");
        });
        builder.HasKey(f => f.Id);

        builder.Property(f => f.Code).HasMaxLength(ReviewFinding.CodeMaxLength).IsUnicode(false).IsRequired();
        builder.Property(f => f.Tier).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(f => f.Field).HasMaxLength(ReviewFinding.FieldMaxLength).IsRequired();
        builder.Property(f => f.SubjectSha256).HasMaxLength(AuditEntry.Sha256Length).IsFixedLength().IsRequired();
        builder.Property(f => f.EvidenceRefsJson).HasMaxLength(ReviewFinding.EvidenceRefsMaxLength).IsRequired();

        builder.HasIndex(f => new { f.ChainId, f.Step, f.Id }).HasDatabaseName("IX_ReviewFindings_ChainId_Step_Id");
        builder.HasOne<ReviewChain>().WithMany().HasForeignKey(f => f.ChainId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ReviewFinding>().WithMany().HasForeignKey(f => f.DisputesFindingId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ReviewFinding>().WithMany().HasForeignKey(f => f.DuplicateOfFindingId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ReviewFindingAnswerConfiguration : IEntityTypeConfiguration<ReviewFindingAnswer>
{
    public void Configure(EntityTypeBuilder<ReviewFindingAnswer> builder)
    {
        builder.ToTable("ReviewFindingAnswers", table =>
        {
            table.HasCheckConstraint("CK_ReviewFindingAnswers_Kind", EnumColumn.IsOneOf<ReviewAnswerKind>("Kind"));
            table.HasCheckConstraint("CK_ReviewFindingAnswers_Reason", $"([Kind] = N'{nameof(ReviewAnswerKind.Reason)}' AND [Reason] IS NOT NULL) OR ([Kind] = N'{nameof(ReviewAnswerKind.ProductionConfirmed)}' AND [Reason] IS NULL)");
        });
        builder.HasKey(a => a.Id);

        builder.Property(a => a.Kind).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(a => a.Reason).HasMaxLength(ReviewFindingAnswer.ReasonMaxLength);

        builder.HasIndex(a => a.FindingId).IsUnique().HasDatabaseName("UX_ReviewFindingAnswers_FindingId");
        builder.HasOne<ReviewFinding>().WithMany().HasForeignKey(a => a.FindingId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ReviewFindingAnswer>().WithMany().HasForeignKey(a => a.CarriedFromAnswerId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ReviewInformationalAckConfiguration : IEntityTypeConfiguration<ReviewInformationalAck>
{
    public void Configure(EntityTypeBuilder<ReviewInformationalAck> builder)
    {
        builder.ToTable("ReviewInformationalAcks");
        builder.HasKey(a => a.Id);

        builder.HasIndex(a => a.ChainId).IsUnique().HasDatabaseName("UX_ReviewInformationalAcks_ChainId");
        builder.HasOne<ReviewChain>().WithMany().HasForeignKey(a => a.ChainId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ReviewChainStartConfiguration : IEntityTypeConfiguration<ReviewChainStart>
{
    public void Configure(EntityTypeBuilder<ReviewChainStart> builder)
    {
        builder.ToTable("ReviewChainStarts", table => table.HasCheckConstraint("CK_ReviewChainStarts_Count", "[Count] >= 0"));
        builder.HasKey(s => s.Id);

        builder.HasIndex(s => new { s.UserId, s.Day }).IsUnique().HasDatabaseName("UX_ReviewChainStarts_UserId_Day");
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}
