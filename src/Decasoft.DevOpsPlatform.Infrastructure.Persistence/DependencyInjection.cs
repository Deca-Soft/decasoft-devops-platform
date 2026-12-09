using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Changes;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Jobs;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Settings;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence;

/// <summary>Registration of the persistence layer (docs/17, docs/20).</summary>
public static class DependencyInjection
{
    public static IServiceCollection AddPersistence(this IServiceCollection services, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        // Scoped (default): one context per operation; never shared across threads. No pooling,
        // because the context receives the scoped ICurrentUser.
        services.AddDbContext<PlatformDbContext>(options => options
            .UseAzureSql(connectionString, sql => sql.EnableRetryOnFailure())
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking));

        services.AddScoped<IUnitOfWork, EfUnitOfWork>();
        services.AddScoped<IResourceChangeRecordRepository, Changes.ResourceChangeRecordRepository>();
        services.AddScoped<IInventoryItemRepository, Inventory.InventoryItemRepository>();
        services.AddScoped<IInventoryScanRepository, Inventory.InventoryScanRepository>();
        services.AddScoped<IInventoryRunRepository, Inventory.InventoryRunRepository>();
        services.AddScoped<IInventoryRemovalRefusalRepository, Inventory.InventoryRemovalRefusalRepository>();
        services.AddScoped<IAuditEntryRepository, Audit.AuditEntryRepository>();
        services.AddScoped<IJobLeaseRepository, Jobs.JobLeaseRepository>();
        services.AddScoped<IUserRepository, Users.UserRepository>();
        services.AddScoped<IProjectRepository, Projects.ProjectRepository>();
        services.AddScoped<IProjectEnvironmentRepository, Projects.ProjectEnvironmentRepository>();
        services.AddScoped<IProjectMemberRepository, Projects.ProjectMemberRepository>();
        services.AddScoped<IChangeRequestRepository, Requests.ChangeRequestRepository>();
        services.AddScoped<IPreviewRunRepository, Previews.PreviewRunRepository>();
        services.AddScoped<IRunVerificationRepository, Verifications.RunVerificationRepository>();
        services.AddScoped<IPlatformRunRepository, Requests.PlatformRunRepository>();
        services.AddScoped<INotificationRepository, Notifications.NotificationRepository>();
        services.AddScoped<IConversationRepository, Conversations.ConversationRepository>();
        services.AddScoped<IAgentTurnRepository, Conversations.AgentTurnRepository>();
        services.AddScoped<IAgentToolCallRepository, Conversations.AgentToolCallRepository>();
        services.AddScoped<Domain.Reviews.IReviewRepository, Reviews.ReviewRepository>();
        services.AddScoped<IInventoryToolReads, Inventory.InventoryToolReads>();
        services.AddScoped<IPlatformSettingRepository, Settings.PlatformSettingRepository>();
        return services;
    }
}
