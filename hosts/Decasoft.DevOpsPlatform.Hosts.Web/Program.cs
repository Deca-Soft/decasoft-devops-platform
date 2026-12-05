using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Hosts.Web;
using Decasoft.DevOpsPlatform.Hosts.Web.Components;
using Decasoft.DevOpsPlatform.Hosts.Web.Inventory;
using Decasoft.DevOpsPlatform.Infrastructure.Azure;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Web;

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

// Fails closed until signed-in users are mapped to platform users: saving an auditable entity throws
// (no entity derives from AuditableEntity yet, so no save reads the user today).
builder.Services.AddScoped<ICurrentUser, NotSignedInUser>();

// Singleton: holds only the root IServiceScopeFactory and opens a new scope per operation.
builder.Services.AddSingleton<IOperationRunner, ScopedOperationRunner>();

builder.Services.AddOptions<InventorySyncOptions>()
    .BindConfiguration(InventorySyncOptions.SectionName)
    .ValidateOnStart();
// Singleton: stateless, like the validators the options system registers itself.
builder.Services.AddSingleton<IValidateOptions<InventorySyncOptions>, InventorySyncOptionsValidator>();
// Singleton: the hosted job lives as long as the app, and "Scan now" must reach that same instance's queue.
builder.Services.AddSingleton<InventorySyncJob>();
builder.Services.AddSingleton<IInventorySyncTrigger>(sp => sp.GetRequiredService<InventorySyncJob>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<InventorySyncJob>());

builder.Services.AddOptions<EntraSignInOptions>()
    .BindConfiguration(EntraSignInOptions.SectionName)
    .ValidateOnStart();
// Singleton: stateless, like the validators the options system registers itself.
builder.Services.AddSingleton<IValidateOptions<EntraSignInOptions>, EntraSignInOptionsValidator>();

builder.Services.AddAuthentication(OpenIdConnectDefaults.AuthenticationScheme)
    .AddMicrosoftIdentityWebApp(builder.Configuration.GetSection(EntraSignInOptions.SectionName))
    // Without this Microsoft.Identity.Web signs in with an implicit id_token; this switches to the auth code
    // flow, redeemed by MSAL with the configured client credential. No downstream API is called.
    .EnableTokenAcquisitionToCallDownstreamApi()
    .AddInMemoryTokenCaches();
// Mapping would rename the token's "roles" claim to the ClaimTypes.Role URI, which RoleClaimType "roles" never matches.
// Microsoft.Identity.Web builds its own token handler from these options, not from OpenIdConnectOptions.
builder.Services.Configure<MicrosoftIdentityOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
    options.MapInboundClaims = false);
builder.Services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
{
    options.TokenValidationParameters.RoleClaimType = "roles";
    options.TokenValidationParameters.NameClaimType = "name";
});
builder.Services.Configure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, options =>
    options.AccessDeniedPath = "/access-denied");
// Deny by default: a signed-in account without one of the app roles gets nothing, whatever Entra's assignment setting.
builder.Services.AddAuthorization(options =>
    options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireRole(AppRoles.All).Build());
builder.Services.AddCascadingAuthenticationState();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

await TestAuthenticationGuard.ThrowIfTestSchemeOutsideTestingAsync(app.Services, app.Environment);

app.MapDefaultEndpoints();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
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

await app.RunAsync();
