using Decasoft.DevOpsPlatform.Application.Conversations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Web;

namespace Decasoft.DevOpsPlatform.Hosts.Web.InternalAgent;

// Layer 1 of the Internal Agent API (docs/23 §3): which host is calling. Never a default scheme, never in the
// default or fallback policy, so a bearer token opens no page and a session cookie opens no internal endpoint.
internal static class InternalAgentAuthentication
{
    public const string SchemeName = "InternalAgent";
    public const string PolicyName = "InternalAgentCaller";
    public const string CatalogCallerRole = "Agents.CatalogCaller";
    public const string DevelopmentScope = "Agents.DevCaller";
    public const string AzureCliClientId = "04b07795-8ddb-461a-bbee-02f9e1bf7b46";
    public const string RoleClaimType = "roles";

    private const string RoutePrefix = "/internal";
    private const string AgentRoutes = "/internal/v1/agent";

    public static string Authority(string tenantId) => $"{SignInHosts.MicrosoftInstance}{tenantId}/v2.0";

    public static void AddInternalAgentAuthentication(this WebApplicationBuilder builder)
    {
        builder.Services.AddOptions<InternalAgentOptions>()
            .BindConfiguration(InternalAgentOptions.SectionName)
            .ValidateOnStart();
        // Singleton: stateless, like the validators the options system registers itself.
        builder.Services.AddSingleton<IValidateOptions<InternalAgentOptions>, InternalAgentOptionsValidator>();
        // Singleton: immutable, read from the validated options once.
        builder.Services.AddSingleton(sp => new AgentChatAvailability(sp.GetRequiredService<IOptions<InternalAgentOptions>>().Value.IsEnabled));
        // Singleton: stateless over the host's one key ring; a ticket minted by one request is verified by later ones.
        builder.Services.AddSingleton<AgentTickets>();
        if (string.IsNullOrEmpty(builder.Configuration[$"{InternalAgentOptions.SectionName}:{nameof(InternalAgentOptions.ClientId)}"]))
        {
            return;
        }

        // Singleton: stateless, like the validators the options system registers itself.
        builder.Services.AddSingleton<IValidateOptions<JwtBearerOptions>, InternalAgentBearerOptionsValidator>();
        // Before Microsoft.Identity.Web's own Configure: with ValidAudience set it registers no audience validator of its own.
        builder.Services.AddOptions<JwtBearerOptions>(SchemeName).Configure<IOptions<InternalAgentOptions>>((options, internalAgent) =>
        {
            options.MapInboundClaims = false;
            options.IncludeErrorDetails = false;
            options.RequireHttpsMetadata = true;
            options.TokenValidationParameters.ValidAudience = internalAgent.Value.Audience;
            options.TokenValidationParameters.ValidIssuer = Authority(internalAgent.Value.TenantId!);
            options.TokenValidationParameters.RoleClaimType = RoleClaimType;
        });
        builder.Services.AddOptions<MicrosoftIdentityOptions>(SchemeName).Configure<IOptions<InternalAgentOptions>>((options, internalAgent) =>
        {
            options.Instance = SignInHosts.MicrosoftInstance;
            options.TenantId = internalAgent.Value.TenantId;
            options.ClientId = internalAgent.Value.Audience;
        });
        builder.Services.AddAuthentication().AddMicrosoftIdentityWebApi(_ => { }, _ => { }, SchemeName);
        // Microsoft.Identity.Web's issuer validator accepts the tenant's v1 issuer too; without it only ValidIssuer passes.
        builder.Services.PostConfigure<JwtBearerOptions>(SchemeName, options => options.TokenValidationParameters.IssuerValidator = null);
        builder.Services.AddOptions<AuthorizationOptions>().Configure<IOptions<InternalAgentOptions>>((options, internalAgent) =>
            options.AddPolicy(PolicyName, CallerPolicy(internalAgent.Value)));
    }

    // Here rather than ValidateOnStart, as for the sign-in options: a failure names the setting before anything else runs.
    public static void ThrowIfInvalid(IServiceProvider services)
    {
        if (services.GetRequiredService<IOptions<InternalAgentOptions>>().Value.IsEnabled)
        {
            _ = services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(SchemeName);
        }
    }

    // A refusal under /internal is for a program, not a person: never re-executed into a page, never a redirect.
    public static void UseInternalAgentResponses(this WebApplication app) =>
        app.Use(next => context =>
        {
            if (!context.Request.Path.StartsWithSegments(RoutePrefix, StringComparison.OrdinalIgnoreCase))
            {
                return next(context);
            }

            if (context.Features.Get<IStatusCodePagesFeature>() is { } statusCodePages)
            {
                statusCodePages.Enabled = false;
            }

            if (context.GetEndpoint()?.Metadata.GetMetadata<InternalAgentEndpoint>() is null)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }

            return next(context);
        });

    public static void MapInternalAgentApi(this WebApplication app)
    {
        if (!app.Services.GetRequiredService<IOptions<InternalAgentOptions>>().Value.IsEnabled)
        {
            return;
        }

        var agent = app.MapGroup(AgentRoutes)
            .RequireAuthorization(PolicyName)
            .WithMetadata(new InternalAgentEndpoint());
        agent.MapGet("/ping", () => Results.NoContent());
        agent.MapAgentTurns();
    }

    private static AuthorizationPolicy CallerPolicy(InternalAgentOptions settings)
    {
        var policy = new AuthorizationPolicyBuilder(SchemeName).RequireAuthenticatedUser();
        if (settings.IsDevelopmentCaller)
        {
            var callers = settings.DevelopmentCallerObjectIds.Select(Guid.Parse).ToHashSet();
            return policy.RequireAssertion(context => IsDevelopmentCaller(context.User, callers)).Build();
        }

        var agents = Guid.Parse(settings.AgentsObjectId!);
        return policy
            .RequireRole(CatalogCallerRole)
            .RequireAssertion(context => SingleValue(context.User, "idtyp") == "app" && IsObjectId(context.User, agents))
            .Build();
    }

    // Entra emits idtyp only in app-only tokens by default, so a person's token through Azure CLI has none (or 'user' when configured).
    private static bool IsDevelopmentCaller(ClaimsPrincipal user, HashSet<Guid> callers) =>
        user.FindAll("idtyp").Select(claim => claim.Value).ToList() is [] or ["user"]
        && SingleValue(user, "azp") == AzureCliClientId
        && SingleValue(user, "scp")?.Split(' ').Contains(DevelopmentScope, StringComparer.Ordinal) == true
        && Guid.TryParseExact(SingleValue(user, "oid"), "D", out var objectId)
        && callers.Contains(objectId);

    private static bool IsObjectId(ClaimsPrincipal user, Guid expected) =>
        Guid.TryParseExact(SingleValue(user, "oid"), "D", out var objectId) && objectId == expected;

    private static string? SingleValue(ClaimsPrincipal user, string type) =>
        user.FindAll(type).ToList() is [var claim] ? claim.Value : null;

    private sealed class InternalAgentEndpoint;
}
