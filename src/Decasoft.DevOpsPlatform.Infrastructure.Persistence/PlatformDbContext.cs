using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence;

/// <summary>
/// The platform's database context. Internal: only repositories and the unit of work in this
/// assembly touch it, and this assembly references Domain only (docs/17).
/// Audit stamps are set by overriding SaveChanges, which Learn names as the simpler option
/// to an interceptor (learn.microsoft.com/ef/core/logging-events-diagnostics/interceptors).
/// </summary>
internal sealed class PlatformDbContext(
    DbContextOptions<PlatformDbContext> options,
    ICurrentUser currentUser,
    TimeProvider timeProvider) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        // One IEntityTypeConfiguration per entity, applied explicitly as entities are added.
        modelBuilder.ApplyConfiguration(new Changes.ResourceChangeRecordConfiguration());
        modelBuilder.ApplyConfiguration(new Inventory.InventoryItemConfiguration());
        modelBuilder.ApplyConfiguration(new Inventory.InventoryScanConfiguration());
        modelBuilder.ApplyConfiguration(new Inventory.InventoryRunConfiguration());
        modelBuilder.ApplyConfiguration(new Inventory.InventoryRemovalRefusalConfiguration());
        modelBuilder.ApplyConfiguration(new Audit.AuditEntryConfiguration());
        modelBuilder.ApplyConfiguration(new Jobs.JobLeaseConfiguration());
        modelBuilder.ApplyConfiguration(new Users.UserConfiguration());
        modelBuilder.ApplyConfiguration(new Projects.ProjectConfiguration());
        modelBuilder.ApplyConfiguration(new Projects.ProjectEnvironmentConfiguration());
        modelBuilder.ApplyConfiguration(new Projects.ProjectMemberConfiguration());
        modelBuilder.ApplyConfiguration(new Requests.ChangeRequestConfiguration());
        modelBuilder.ApplyConfiguration(new Requests.ChangeRequestVersionConfiguration());
        modelBuilder.ApplyConfiguration(new Requests.ChangeRequestParameterConfiguration());
        modelBuilder.ApplyConfiguration(new Previews.PreviewRunConfiguration());
        modelBuilder.ApplyConfiguration(new Previews.PreviewRunChangeConfiguration());
        modelBuilder.ApplyConfiguration(new Requests.PlatformRunConfiguration());
        modelBuilder.ApplyConfiguration(new Verifications.RunVerificationConfiguration());
        modelBuilder.ApplyConfiguration(new Verifications.RunVerificationChangeConfiguration());
        modelBuilder.ApplyConfiguration(new Verifications.RunVerificationStackResourceConfiguration());
        modelBuilder.ApplyConfiguration(new Requests.ChangeRequestDecisionConfiguration());
        modelBuilder.ApplyConfiguration(new Requests.ChangeRequestRunConfiguration());
        modelBuilder.ApplyConfiguration(new Notifications.NotificationConfiguration());
        modelBuilder.ApplyConfiguration(new Conversations.ConversationConfiguration());
        modelBuilder.ApplyConfiguration(new Conversations.ConversationMessageConfiguration());
        modelBuilder.ApplyConfiguration(new Conversations.AgentTurnConfiguration());
        modelBuilder.ApplyConfiguration(new Conversations.AgentModelCallConfiguration());
        modelBuilder.ApplyConfiguration(new Conversations.AgentToolCallStartConfiguration());
        modelBuilder.ApplyConfiguration(new Conversations.AgentToolCallResultConfiguration());
        modelBuilder.ApplyConfiguration(new Conversations.AgentPromptVersionConfiguration());
        modelBuilder.ApplyConfiguration(new Settings.PlatformSettingConfiguration());
        modelBuilder.ApplyConfiguration(new Reviews.ReviewChainConfiguration());
        modelBuilder.ApplyConfiguration(new Reviews.ReviewStepStartConfiguration());
        modelBuilder.ApplyConfiguration(new Reviews.ReviewStepOutcomeConfiguration());
        modelBuilder.ApplyConfiguration(new Reviews.ReviewFindingConfiguration());
        modelBuilder.ApplyConfiguration(new Reviews.ReviewFindingAnswerConfiguration());
        modelBuilder.ApplyConfiguration(new Reviews.ReviewInformationalAckConfiguration());
        modelBuilder.ApplyConfiguration(new Reviews.ReviewChainStartConfiguration());
        base.OnModelCreating(modelBuilder);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess) =>
        throw new NotSupportedException("Use SaveChangesAsync: all database I/O is asynchronous.");

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampAuditColumns();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void StampAuditColumns()
    {
        var pending = ChangeTracker.Entries<AuditableEntity>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified)
            .ToList();
        if (pending.Count == 0)
        {
            return;
        }

        var userId = currentUser.UserId;
        var now = timeProvider.GetUtcNow();
        foreach (var entry in pending)
        {
            if (entry.State == EntityState.Added)
            {
                AuditStamper.MarkCreated(entry.Entity, userId, now);
            }
            // A row whose only change is its Version is held against a concurrent edit (a request opening on an environment, a
            // child added to a project), not edited: its last editor stays who they were.
            else if (entry.Properties.Any(property => property.IsModified && property.Metadata.Name != nameof(AuditableEntity.Version)))
            {
                AuditStamper.MarkModified(entry.Entity, userId, now);
            }
        }
    }
}
