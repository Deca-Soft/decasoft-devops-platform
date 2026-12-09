using Decasoft.DevOpsPlatform.Application.Conversations.Agent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Infrastructure.Claude;

public static class DependencyInjection
{
    /// <summary>The <c>claude</c> CLI as the model engine, with its settings checked at start-up (docs/23 §8.1, §8.2).</summary>
    public static IServiceCollection AddClaudeCli(this IServiceCollection services)
    {
        services.AddOptions<ClaudeCredentialOptions>().BindConfiguration(ClaudeCredentialOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<ClaudeCredentialOptions>, ClaudeCredentialOptionsValidator>();
        services.AddOptions<ClaudeCliOptions>().BindConfiguration(ClaudeCliOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<ClaudeCliOptions>, ClaudeCliOptionsValidator>();

        // Singleton: stateless; it starts one process per turn.
        services.AddSingleton<IClaudeProcessLauncher, ClaudeProcessLauncher>();
        // Singleton: the MCP endpoint and every running turn of this process must share the open sessions.
        services.AddSingleton<McpSessions>();
        // Singleton: set once when the loopback listener starts, read by every turn.
        services.AddSingleton<McpEndpointAddress>();
        // Singleton: stateless per call; a turn's state lives in its own call.
        services.AddSingleton<IAgentModel, ClaudeCliModel>();
        // Singleton: stateless per call; a review step's state lives in its own call.
        services.AddSingleton<IReviewModel, ClaudeCliReviewer>();
        return services;
    }
}
