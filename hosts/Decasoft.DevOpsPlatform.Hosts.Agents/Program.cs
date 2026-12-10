using System.Text;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Conversations.Agent;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;
using Decasoft.DevOpsPlatform.Infrastructure.Claude;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Agents;

internal static class AgentsProgram
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.AddServiceDefaults();
        builder.Services.Configure<ServiceProviderOptions>(options =>
        {
            options.ValidateScopes = true;
            options.ValidateOnBuild = true;
        });

        // Loopback only: the one listener is the MCP endpoint the CLI calls (docs/23 §8.2); nothing outside this machine reaches it.
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddOptions<AgentLimits>().BindConfiguration(AgentLimits.SectionName);
        builder.Services.AddOptions<InternalAgentClientOptions>().BindConfiguration(InternalAgentClientOptions.SectionName).ValidateOnStart();
        builder.Services.AddSingleton<IValidateOptions<InternalAgentClientOptions>, InternalAgentClientOptionsValidator>();
        // Singleton: it caches the Layer 1 token for every call of this process.
        builder.Services.AddSingleton<IInternalApiToken, InternalApiToken>();
        #pragma warning disable EXTEXP0001 // Experimental, but the documented way to take ServiceDefaults' handler off one client.
        builder.Services.AddHttpClient<InternalAgentApiClient>((sp, http) =>
            {
                http.BaseAddress = sp.GetRequiredService<IOptions<InternalAgentClientOptions>>().Value.WebBaseUrl;
                // Each call passes its own deadline (docs/23 §8 "HTTP clients"): the claim's long poll outlasts any default.
                http.Timeout = Timeout.InfiniteTimeSpan;
            })
            .RemoveAllResilienceHandlers();
        #pragma warning restore EXTEXP0001

        builder.Services.AddClaudeCli();
        // Singleton: the catalog's definitions, fixed at start-up like the Web host's.
        builder.Services.AddSingleton(new McpServer(new AgentToolCatalog(AgentToolServices.Catalog).Definitions));
        // Singleton: computed once at start-up; every claim sends it.
        builder.Services.AddSingleton(sp => new AgentPromptStamp(
            sp.GetRequiredService<IAgentModel>(), ChatPrompt.SystemPrompt, new AgentToolCatalog(AgentToolServices.Catalog).Definitions));
        // Singleton: computed once at start-up, where a reviewer prompt over its bound stops the host.
        builder.Services.AddSingleton(sp => new ReviewerPromptStamps(sp.GetRequiredService<IReviewModel>(), ReviewerPrompts.SystemPrompt));
        builder.Services.AddScoped<AgentTurnRunner>();
        builder.Services.AddHostedService<AgentWorker>();

        var app = builder.Build();

        app.MapPost("/mcp", McpEndpoint.HandleAsync);
        app.MapDefaultEndpoints();

        app.Lifetime.ApplicationStarted.Register(() =>
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            app.Services.GetRequiredService<McpEndpointAddress>().Endpoint = new Uri(new Uri(address), "/mcp");
        });

        await app.RunAsync();
    }
}

internal static class McpEndpoint
{
    public static async Task<IResult> HandleAsync(HttpContext http, McpSessions sessions, McpServer server)
    {
        // A browser always sends Origin; the CLI never does (an earlier platform's PlatformMcpEndpoint rule).
        if (http.Request.Headers.Origin.Count > 0)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var authorization = http.Request.Headers.Authorization.ToString();
        var session = authorization.StartsWith("Bearer ", StringComparison.Ordinal) ? sessions.Find(authorization["Bearer ".Length..]) : null;
        if (session is null)
        {
            return Results.Unauthorized();
        }

        if (http.Request.ContentLength > McpServer.MaxRequestBytes)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        // A body with no declared length is read only up to the limit.
        var buffer = new char[McpServer.MaxRequestBytes + 1];
        using var reader = new StreamReader(http.Request.Body, Encoding.UTF8);
        var read = await reader.ReadBlockAsync(buffer, http.RequestAborted).ConfigureAwait(false);
        if (read > McpServer.MaxRequestBytes)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        var body = new string(buffer, 0, read);
        var answer = await server.HandleAsync(body, session, http.RequestAborted).ConfigureAwait(false);
        return answer is null ? Results.Accepted() : Results.Text(answer, "application/json", Encoding.UTF8);
    }
}
