using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Hosts.Web;
using Decasoft.DevOpsPlatform.Hosts.Web.Components;
using Decasoft.DevOpsPlatform.Hosts.Web.Conversations;
using Decasoft.DevOpsPlatform.Hosts.Web.InternalAgent;
using Decasoft.DevOpsPlatform.Hosts.Web.Inventory;
using Decasoft.DevOpsPlatform.Hosts.Web.Notifications;
using Decasoft.DevOpsPlatform.Hosts.Web.Previews;
using Decasoft.DevOpsPlatform.Infrastructure.Azure;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Executions;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Previews;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Inventory;
using Decasoft.DevOpsPlatform.Web.UI.Time;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.FluentUI.AspNetCore.Components;
using Microsoft.Identity.Client;
using Microsoft.Identity.Web;
using Microsoft.Identity.Web.TokenCacheProviders;
using Microsoft.Identity.Web.TokenCacheProviders.InMemory;

var builder = WebApplication.CreateBuilder(args);

// Scope validation in every environment: a Singleton holding a Scoped service fails at start (docs/17).
builder.Host.UseDefaultServiceProvider(options =>
{
    options.ValidateScopes = true;
    options.ValidateOnBuild = true;
});

builder.AddServiceDefaults();

// Same layer order in every host (docs/17).
builder.Services.AddApplication();
builder.Services.AddPersistence(
    builder.Configuration.GetConnectionString("platformdb")
        ?? throw new InvalidOperationException("Connection string 'platformdb' is missing."));
builder.Services.AddAzureAdapters();

builder.Services.AddScoped<OperationUser>();
builder.Services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<OperationUser>());
builder.Services.AddScoped<IJobActor>(sp => sp.GetRequiredService<OperationUser>());
builder.Services.AddScoped<IStepUpEvidence>(sp => sp.GetRequiredService<OperationUser>());
builder.Services.AddScoped<IOperationRunner, ScopedOperationRunner>();
// Singleton: holds only the root scope factory and opens a new scope per job step.
builder.Services.AddSingleton<IBackgroundOperationRunner, BackgroundOperationRunner>();

builder.Services.AddOptions<InventorySyncOptions>()
    .BindConfiguration(InventorySyncOptions.SectionName)
    .ValidateOnStart();
// Singleton: stateless, like the validators the options system registers itself.
builder.Services.AddSingleton<IValidateOptions<InventorySyncOptions>, InventorySyncOptionsValidator>();
// Singleton: immutable, built once from the validated options.
builder.Services.AddSingleton(sp => new InventoryConfiguredGroups(sp.GetRequiredService<IOptions<InventorySyncOptions>>().Value.ToScopes()));
// Singleton: the hosted job lives as long as the app, and "Scan now" must reach that same instance's queue.
builder.Services.AddSingleton<InventorySyncJob>();
builder.Services.AddSingleton<IInventorySyncTrigger>(sp => sp.GetRequiredService<InventorySyncJob>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<InventorySyncJob>());
// Singleton: the job and every open Inventory page of this process must share it; it holds those pages' handlers (docs/17).
builder.Services.AddSingleton<InventoryRunNotifier>();
// Singleton: the job's side of that one notifier.
builder.Services.AddSingleton<IInventoryRunPublisher>(sp => sp.GetRequiredService<InventoryRunNotifier>());
// Singleton: the pages' side of that one notifier, a separate object with no publish method a page could cast to.
builder.Services.AddSingleton(sp => sp.GetRequiredService<InventoryRunNotifier>().Events);

builder.Services.AddOptions<PreviewJobOptions>()
    .BindConfiguration(PreviewJobOptions.SectionName)
    .ValidateOnStart();
// Singleton: stateless, like the validators the options system registers itself.
builder.Services.AddSingleton<IValidateOptions<PreviewJobOptions>, PreviewJobOptionsValidator>();
// Singleton: the hosted job lives as long as the app, and a queued preview must wake that same instance.
builder.Services.AddSingleton<PreviewJob>();
builder.Services.AddSingleton<IPreviewQueueTrigger>(sp => sp.GetRequiredService<PreviewJob>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<PreviewJob>());
// Singleton: stateless, like the validators the options system registers itself.
builder.Services.AddSingleton<IValidateOptions<PreviewIdentityOptions>, PreviewIdentityHostValidator>();
// Singleton: stateless, like the validators the options system registers itself.
builder.Services.AddSingleton<IValidateOptions<ExecutionIdentityOptions>, ExecutionIdentityHostValidator>();

builder.Services.AddOptions<NotificationCleanupOptions>()
    .BindConfiguration(NotificationCleanupOptions.SectionName)
    .ValidateOnStart();
// Singleton: stateless, like the validators the options system registers itself.
builder.Services.AddSingleton<IValidateOptions<NotificationCleanupOptions>, NotificationCleanupOptionsValidator>();
// Singleton, as every hosted service: one loop for the app's lifetime.
builder.Services.AddHostedService<NotificationCleanupJob>();

builder.Services.AddOptions<TranscriptRetentionOptions>()
    .BindConfiguration(TranscriptRetentionOptions.SectionName)
    .ValidateOnStart();
// Singleton: stateless, like the validators the options system registers itself.
builder.Services.AddSingleton<IValidateOptions<TranscriptRetentionOptions>, TranscriptRetentionOptionsValidator>();
// Singleton, as every hosted service: one loop for the app's lifetime.
builder.Services.AddHostedService<TranscriptRetentionJob>();
// Singleton, as every hosted service: one loop for the app's lifetime.
builder.Services.AddHostedService<ReviewSweepJob>();

builder.Services.AddOptions<AgentLimits>()
    .BindConfiguration(AgentLimits.SectionName)
    .ValidateOnStart();
// Singleton: stateless, like the validators the options system registers itself.
builder.Services.AddSingleton<IValidateOptions<AgentLimits>, AgentLimitsValidator>();
// Singleton: stateless, like the validators the options system registers itself.
builder.Services.AddSingleton<IValidateOptions<AgentLimits>, NoClaudeCredentialValidator>();
// Singleton: immutable, the validated options themselves.
builder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<AgentLimits>>().Value);

builder.Services.AddOptions<EntraSignInOptions>()
    .BindConfiguration(EntraSignInOptions.SectionName)
    .ValidateOnStart();
// Singleton: stateless, like the validators the options system registers itself.
builder.Services.AddSingleton<IValidateOptions<EntraSignInOptions>, EntraSignInOptionsValidator>();

builder.Services.AddOptions<EntraCheckOptions>()
    .BindConfiguration(EntraCheckOptions.SectionName)
    .ValidateOnStart();
// Singleton: stateless, like the validators the options system registers itself.
builder.Services.AddSingleton<IValidateOptions<EntraCheckOptions>, EntraCheckOptionsValidator>();
// Singleton: immutable, built once from the validated options.
builder.Services.AddSingleton(sp => new EntraCheckSettings(
    sp.GetRequiredService<IOptions<EntraCheckOptions>>().Value.ServicePrincipalId is { } servicePrincipalId
        ? new EntraApplication(servicePrincipalId, Guid.Parse(sp.GetRequiredService<IOptions<EntraSignInOptions>>().Value.ClientId!))
        : null));

builder.Services.AddOptions<SignInSessionOptions>()
    .BindConfiguration(SignInSessionOptions.SectionName)
    .ValidateOnStart();
// Singleton: stateless, like the validators the options system registers itself.
builder.Services.AddSingleton<IValidateOptions<SignInSessionOptions>, SignInSessionOptionsValidator>();

builder.Services.AddOptions<CircuitHubOptions>()
    .BindConfiguration(CircuitHubOptions.SectionName)
    .ValidateOnStart();
// Singleton: stateless, like the validators the options system registers itself.
builder.Services.AddSingleton<IValidateOptions<CircuitHubOptions>, CircuitHubOptionsValidator>();

builder.Services.AddAuthentication(OpenIdConnectDefaults.AuthenticationScheme)
    .AddMicrosoftIdentityWebApp(builder.Configuration.GetSection(EntraSignInOptions.SectionName))
    // Without this Microsoft.Identity.Web signs in with an implicit id_token; this switches to the auth code
    // flow, redeemed by MSAL with the configured client credential. No downstream API is called.
    .EnableTokenAcquisitionToCallDownstreamApi()
    // MSAL stores each user's tokens on redemption, and nothing reads them afterwards: kept short and capped.
    .AddInMemoryTokenCaches(tokenCache => tokenCache.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5));
// Singleton: MSAL's own capped cache; a size limit on the app-wide IMemoryCache would make every unsized entry elsewhere throw.
const string msalTokenCacheKey = "msal-token-cache";
builder.Services.AddKeyedSingleton<IMemoryCache>(msalTokenCacheKey, (_, _) => new MemoryCache(new MemoryCacheOptions { SizeLimit = 16 * 1024 * 1024 }));
// Singleton: as Microsoft.Identity.Web registers it, over the cache above instead of the shared one.
builder.Services.Replace(ServiceDescriptor.Singleton<IMsalTokenCacheProvider>(sp => new MsalMemoryTokenCacheProvider(
    sp.GetRequiredKeyedService<IMemoryCache>(msalTokenCacheKey),
    sp.GetRequiredService<IOptions<MsalMemoryTokenCacheOptions>>())));
// A resilience retry or attempt timeout re-posts the one-time code: invalid_grant. MSAL retries 5xx once itself (docs/17 "HTTP clients").
#pragma warning disable EXTEXP0001 // Experimental, but the documented way to take ServiceDefaults' handler off one client.
builder.Services.AddHttpClient(MsalHttpClientFactory.HttpClientName).RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
// Singleton: MSAL keeps the factory for the app's lifetime; it asks IHttpClientFactory for a new client on every call.
builder.Services.Replace(ServiceDescriptor.Singleton<IMsalHttpClientFactory, MsalHttpClientFactory>());
// Singleton: stateless, like the validators the options system registers itself.
builder.Services.AddSingleton<IValidateOptions<OpenIdConnectOptions>, OpenIdConnectOptionsValidator>();
// Mapping would rename the token's "roles" claim to the ClaimTypes.Role URI, which RoleClaimType "roles" never matches.
// Microsoft.Identity.Web builds its own token handler from these options, not from OpenIdConnectOptions.
builder.Services.Configure<MicrosoftIdentityOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
    options.MapInboundClaims = false);
builder.Services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
{
    options.TokenValidationParameters.RoleClaimType = "roles";
    options.TokenValidationParameters.NameClaimType = "name";
});
// PostConfigure, so it wraps the token-validated handler Microsoft.Identity.Web sets in its own configuration.
builder.Services.AddOptions<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme)
    .PostConfigure<IOptions<SignInSessionOptions>, TimeProvider>((options, session, time) =>
        PlatformSignIn.AddPlatformSessionOnTokenValidated(options, session.Value, time));
// After the session's, so the nonce is checked before Microsoft.Identity.Web's handler or any user is registered.
builder.Services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, PlatformSignIn.CheckNonceOnTokenValidated);
builder.Services.AddOptions<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme)
    .PostConfigure<ILoggerFactory>((options, loggers) =>
    {
        PlatformSignIn.HideEntraErrorTextOnMessageReceived(options);
        PlatformSignIn.HandleRemoteFailures(options, loggers.CreateLogger(typeof(PlatformSignIn)));
    });
// Microsoft.Identity.Web adds offline_access to get a refresh token; nothing here uses one, so sign-in does not ask for it.
builder.Services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
    options.Scope.Remove("offline_access"));
builder.Services.AddOptions<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme)
    .Configure<IOptions<SignInSessionOptions>>((options, session) =>
    {
        options.AccessDeniedPath = "/access-denied";
        options.ExpireTimeSpan = session.Value.Lifetime;
        options.SlidingExpiration = false;
        // The browser keeps a __Host- cookie only when it is Secure, for path / and without a Domain: no subdomain can plant one.
        options.Cookie.Name = PlatformSignIn.SessionCookieName;
        options.Cookie.Path = "/";
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.HttpOnly = true;
        // Not Strict: the redirect that ends Entra's cross-site form_post to /signin-oidc would arrive without the new cookie.
        options.Cookie.SameSite = SameSiteMode.Lax;
    });
// PostConfigure, so it wraps any principal check Microsoft.Identity.Web sets on the cookie.
builder.Services.AddOptions<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme)
    .PostConfigure<TimeProvider>((options, time) => PlatformSignIn.RejectEndedSessionsOnValidatePrincipal(options, time));
// Deny by default: a signed-in account without one of the app roles gets nothing, whatever Entra's assignment setting.
builder.Services.AddAuthorization(options =>
{
    var anyAppRole = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireRole(AppRoles.All).Build();
    options.FallbackPolicy = anyAppRole;
    options.DefaultPolicy = anyAppRole;
    options.AddPolicy(AuthorizationPolicies.AnyAppRole, anyAppRole);
    options.AddPolicy(AuthorizationPolicies.SignedIn, policy => policy.RequireAuthenticatedUser());
});
builder.AddInternalAgentAuthentication();
// Singleton: stateless, like ASP.NET Core's own result handler that it wraps.
builder.Services.Replace(ServiceDescriptor.Singleton<IAuthorizationMiddlewareResultHandler, ForbiddenRequestLogging>());
builder.Services.AddCascadingAuthenticationState();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
// After AddRazorComponents, so it replaces the non-revalidating provider registered there.
builder.Services.AddScoped<AuthenticationStateProvider, SessionAuthenticationStateProvider>();
builder.Services.AddScoped<CircuitHandler, SessionCheckCircuitHandler>();
builder.Services.AddFluentUIComponents();
builder.Services.AddScoped<IUserTimeZone, UserTimeZone>();
var environmentName = builder.Environment.EnvironmentName;
builder.Services.AddCascadingValue(_ => new ShellEnvironment(environmentName));
// The supplier is Scoped, so each circuit gets its own: the choice outlives the page, never the circuit.
builder.Services.AddCascadingValue(_ => new InventoryViewChoices());

var app = builder.Build();

// Entra settings first, here rather than ValidateOnStart: with them invalid, building the handler options throws inside
// Microsoft.Identity.Web, and that exception would hide the validator's message.
_ = app.Services.GetRequiredService<IOptions<EntraSignInOptions>>().Value;
_ = app.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme);
InternalAgentAuthentication.ThrowIfInvalid(app.Services);

// The catalog checks every tool when built: a tool without an authorizer row stops the host here (docs/23 §4.2).
_ = app.Services.GetRequiredService<Decasoft.DevOpsPlatform.Application.Conversations.Tools.AgentToolCatalog>();
await TestAuthenticationGuard.ThrowIfTestSchemeOutsideTestingAsync(app.Services, builder.Services, app.Environment);
EntraCheckStartup.LogIfOff(app.Services);
// Before the host serves: F1 has no Always On, so otherwise the first scan after every start or idle unload pays for compiling the scanner.
await app.Services.GetRequiredService<SecretScannerWarmUp>().RunAsync();

app.MapDefaultEndpoints();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
// Before the status code pages, so a refused handshake gets a bare 403 instead of a rendered page.
app.UseMiddleware<CircuitHubOriginCheck>();
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
// After the status code pages, so it can turn them off for /internal; a missing internal route stays a bare 404.
app.UseInternalAgentResponses();
app.UseHttpsRedirection();

app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

// The fallback policy covers every endpoint; static assets are the app's public files, needed by the anonymous pages.
app.MapStaticAssets().AllowAnonymous();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(typeof(Decasoft.DevOpsPlatform.Web.UI.Pages.Home).Assembly);
app.MapSignOut();
app.MapStepUp();
app.MapRequestScripts();
app.MapInternalAgentApi();

await app.RunAsync();
