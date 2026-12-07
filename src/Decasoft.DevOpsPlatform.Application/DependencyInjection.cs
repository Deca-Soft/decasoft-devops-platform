using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.Application;

/// <summary>Registration of the application layer. Every host calls it in the same order (docs/17).</summary>
public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Singleton: TimeProvider.System is stateless and thread-safe; tests replace it with FakeTimeProvider.
        services.AddSingleton(TimeProvider.System);

        services.AddScoped<Security.IAuthorizer, Security.RoleAuthorizer>();
        services.AddScoped<Security.IActionGuard, Security.EntraActionGuard>();
        services.AddScoped<Security.IVisibleScopeResolver, Security.VisibleScopeResolver>();

        services.AddScoped<Azure.Inventory.InventoryScanner>();
        services.AddScoped<Azure.Changes.ChangeFeedIngestion>();

        services.AddScoped<Inventory.InventoryGroups>();
        services.AddScoped<Inventory.InventoryQueries>();
        services.AddScoped<Inventory.InventoryScanRequests>();
        services.AddScoped<Inventory.InventoryRemovalApprovals>();
        services.AddScoped<Inventory.InventorySync>();
        services.AddScoped<Inventory.InventoryRuns>();
        services.AddScoped<Inventory.InventoryRetention>();
        services.AddScoped<Jobs.JobLeases>();

        services.AddScoped<Projects.ProjectAdministration>();
        services.AddScoped<Projects.ProjectMemberSearch>();
        services.AddScoped<Projects.EnvironmentScopeChoices>();

        services.AddScoped<Users.UserRegistration>();
        services.AddScoped<Users.UserSessions>();

        // Singleton: stateless; it opens a scope per step through the IBackgroundOperationRunner (itself a Singleton).
        services.AddSingleton<Inventory.InventorySyncCoordinator>();

        // Singleton: immutable. No canary is configured yet (docs/23 §9); the scanner's own rules still run.
        services.AddSingleton(Secrets.CanarySet.None);
        services.AddScoped<Secrets.ISecretScanner, Secrets.SecretScanner>();
        services.AddScoped<Blueprints.TemplateGate>();

        services.AddScoped<Previews.RequestPreviews>();
        services.AddScoped<Previews.PreviewRuns>();
        services.AddScoped<Previews.PreviewExecution>();
        // Singleton: stateless; it opens a scope per step through the IBackgroundOperationRunner (itself a Singleton).
        services.AddSingleton<Previews.PreviewWorker>();

        services.AddScoped<Deployments.DeploymentScriptGenerator>();
        services.AddScoped<Requests.ChangeRequestDrafts>();
        services.AddScoped<Requests.ChangeRequestApprovals>();
        services.AddScoped<Requests.ChangeRequestViews>();

        return services;
    }
}
