using Decasoft.DevOpsPlatform.Application.Conversations.Tools;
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
        services.AddScoped<Security.StepUpCheck>();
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
        // Singleton: every sign-out of this process and every open circuit must share it; it holds the circuits' handlers (docs/17).
        services.AddSingleton<Users.SessionEndNotifier>();

        // Singleton: stateless; it opens a scope per step through the IBackgroundOperationRunner (itself a Singleton).
        services.AddSingleton<Inventory.InventorySyncCoordinator>();

        // Singleton: immutable. No canary is configured yet (docs/23 §9); the scanner's own rules still run.
        services.AddSingleton(Secrets.CanarySet.None);
        services.AddScoped<Secrets.ISecretScanner, Secrets.SecretScanner>();
        // Singleton: stateless; it opens its one scope through the IBackgroundOperationRunner (itself a Singleton).
        services.AddSingleton<Secrets.SecretScannerWarmUp>();
        services.AddScoped<Blueprints.TemplateGate>();

        services.AddScoped<Previews.RequestPreviews>();
        services.AddScoped<Previews.PreviewRuns>();
        services.AddScoped<Previews.PreviewExecution>();
        // Singleton: stateless; it opens a scope per step through the IBackgroundOperationRunner (itself a Singleton).
        services.AddSingleton<Previews.PreviewWorker>();

        services.AddScoped<Verifications.VerificationQueuing>();
        services.AddScoped<Verifications.VerificationRuns>();
        services.AddScoped<Verifications.VerificationResults>();
        services.AddScoped<Verifications.VerificationExecution>();
        // Singleton: stateless; it opens a scope per step through the IBackgroundOperationRunner (itself a Singleton).
        services.AddSingleton<Verifications.VerificationWorker>();

        services.AddScoped<Requests.PlatformRunQueuing>();
        services.AddScoped<Requests.PlatformRunJobRuns>();
        services.AddScoped<Requests.PlatformRunExecution>();
        services.AddScoped<Requests.PlatformRunResults>();
        // Singleton: stateless; it opens a scope per step through the IBackgroundOperationRunner (itself a Singleton).
        services.AddSingleton<Requests.PlatformRunWorker>();

        services.AddScoped<Deployments.DeploymentScriptGenerator>();
        services.AddScoped<Requests.ChangeRequestDrafts>();
        services.AddScoped<Requests.RequestNameChecks>();
        services.AddScoped<Requests.RequestDraftNotices>();
        services.AddScoped<Requests.ChangeRequestApprovals>();
        services.AddScoped<Requests.ChangeRequestViews>();
        services.AddScoped<Requests.ChangeRequestDownloads>();
        services.AddScoped<Requests.ChangeRequestRuns>();
        services.AddScoped<Requests.RequestRunRecorder>();
        services.AddScoped<Requests.ChangeRequestPlatformRuns>();
        services.AddScoped<Requests.PlatformRunChecks>();
        services.AddScoped<Requests.PlatformRunRecorder>();
        services.AddScoped<Requests.RequestRetries>();
        services.AddScoped<Requests.ApprovedScripts>();
        // Singleton: a token issued in the circuit's scope is redeemed in the download request's scope. In memory, so a token
        // reaching another process or outliving a restart is refused: the user clicks Download again.
        services.AddSingleton<Requests.ScriptDownloadTokens>();

        services.AddScoped<Notifications.RequestNotifications>();
        services.AddScoped<Notifications.NotificationInbox>();
        services.AddScoped<Notifications.NotificationItems>();
        services.AddScoped<Notifications.NotificationRetention>();
        // Singleton: stateless; it opens a scope per step through the IBackgroundOperationRunner (itself a Singleton).
        services.AddSingleton<Notifications.NotificationCleanupWorker>();

        services.AddScoped<Conversations.ConversationReads>();
        services.AddScoped<Conversations.TranscriptRetention>();
        services.AddScoped<Conversations.AgentNewTurnCheck>();
        services.AddScoped<Conversations.AgentMessageGate>();
        services.AddScoped<Conversations.AgentSendStore>();
        services.AddScoped<Conversations.AgentChat>();
        services.AddScoped<Conversations.ChatDraftTargets>();
        services.AddScoped<Conversations.ChatDraftRequests>();
        services.AddScoped<Conversations.ChatDraftStarts>();
        services.AddScoped<Conversations.Tools.DraftsGetTool>();
        services.AddScoped<Conversations.ChatDraftViews>();
        services.AddScoped<Conversations.AgentChatOffers>();
        services.AddScoped<Conversations.AgentTurnClaims>();
        services.AddScoped<Conversations.AgentTurnLeases>();
        services.AddScoped<Conversations.AgentTurnFinish>();
        services.AddScoped<Conversations.AgentTurnEnds>();
        services.AddScoped<Reviews.ReviewedVersions>();
        services.AddScoped<Reviews.ReviewStepInputs>();
        services.AddScoped<Reviews.ReviewStepEnds>();
        services.AddScoped<Reviews.ReviewStepComplete>();
        services.AddScoped<Reviews.ReviewChainStarter>();
        services.AddScoped<Reviews.SubmitChecks>();
        services.AddScoped<Reviews.RequesterChains>();
        services.AddScoped<Reviews.SubmitCheckAnswers>();
        services.AddScoped<Reviews.SubmitCheckGate>();
        services.AddScoped<Reviews.SubmitCheckViews>();
        services.AddScoped<Reviews.ApproverCheckViews>();
        services.AddScoped<Conversations.IReviewTurnEnds>(sp => sp.GetRequiredService<Reviews.ReviewStepEnds>());
        services.AddScoped<Conversations.IModelCallBudget, Conversations.UnmeteredModelCallBudget>();
        services.AddScoped<Conversations.AgentOutputCheck>();
        services.AddScoped<Conversations.AgentModelCallReserve>();
        services.AddScoped<Conversations.AgentModelCallComplete>();
        services.AddCatalogTools();

        // Singleton: built once from the tools' registrations, so the host checks the catalog before it serves anything.
        services.AddSingleton<Conversations.Tools.AgentToolCatalog>();
        services.AddScoped<Conversations.Tools.ToolResultCurator>();
        services.AddScoped<Conversations.Tools.AgentToolResults>();
        services.AddScoped<Conversations.Tools.AgentToolRunner>();
        services.AddScoped<Conversations.Tools.AgentToolCalls>();
        // Singleton: the Internal Agent API and every open chat of this process must share it; it holds those pages' handlers
        // (docs/17 "Dependency injection").
        services.AddSingleton<Conversations.AgentConversationNotifier>();
        // Singleton: the pages' side of that one notifier.
        services.AddSingleton(sp => sp.GetRequiredService<Conversations.AgentConversationNotifier>().Events);

        services.AddScoped<Settings.SettingStore>();
        services.AddScoped<Settings.PlatformSettings>();

        // Singleton: every Send and every waiting claim of this process must share it.
        services.AddSingleton<Conversations.AgentTurnSignal>();
        // Singleton: stateless; it opens a scope per step through the IBackgroundOperationRunner (itself a Singleton).
        services.AddSingleton<Conversations.TranscriptRetentionWorker>();
        services.AddScoped<Reviews.ReviewSweep>();

        // Singleton: stateless; it opens a scope per pass through the IBackgroundOperationRunner (itself a Singleton).
        services.AddSingleton<Reviews.ReviewSweepWorker>();

        // Singleton: the request and notification services, the preview job and every open request page, list and bell of this
        // process must share it; it holds those pages' handlers (docs/17 "Dependency injection").
        services.AddSingleton<Requests.RequestEventNotifier>();
        // Singleton: the services' and the job's side of that one notifier.
        services.AddSingleton<Requests.IRequestEventPublisher>(sp => sp.GetRequiredService<Requests.RequestEventNotifier>());
        // Singleton: the pages' side of that one notifier, a separate object with no publish method a page could cast to.
        services.AddSingleton(sp => sp.GetRequiredService<Requests.RequestEventNotifier>().Events);

        return services;
    }
}
