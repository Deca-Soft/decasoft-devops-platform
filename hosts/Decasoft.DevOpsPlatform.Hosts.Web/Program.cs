using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Hosts.Web;
using Decasoft.DevOpsPlatform.Hosts.Web.Components;
using Decasoft.DevOpsPlatform.Hosts.Web.Inventory;
using Decasoft.DevOpsPlatform.Infrastructure.Azure;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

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

// Fails closed until Entra sign-in is added: any save without a signed-in user throws.
builder.Services.AddScoped<ICurrentUser, NotSignedInUser>();

// Singleton: holds only the root IServiceScopeFactory and opens a new scope per operation.
builder.Services.AddSingleton<IOperationRunner, ScopedOperationRunner>();

// Inventory sync: one Singleton that is both the background job and the "Scan now" trigger.
builder.Services.AddOptions<InventorySyncOptions>()
    .BindConfiguration(InventorySyncOptions.SectionName)
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<InventorySyncOptions>, InventorySyncOptionsValidator>();
builder.Services.AddSingleton<InventorySyncJob>();
builder.Services.AddSingleton<IInventorySyncTrigger>(sp => sp.GetRequiredService<InventorySyncJob>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<InventorySyncJob>());

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

app.MapDefaultEndpoints();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(typeof(Decasoft.DevOpsPlatform.Web.UI.Pages.Home).Assembly);

await app.RunAsync();
