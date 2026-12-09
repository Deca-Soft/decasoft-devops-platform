using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.Application.Conversations.Tools;

/// <param name="ResultCode">The code the result row stores; out of scope and not found store the same one (docs/23 §4.2).</param>
/// <param name="LedgerOutcome">The ledger's outcome code, the only place a not-visible reference differs from a missing one.</param>
public sealed record ToolDenial(string ResultCode, string LedgerOutcome);

/// <summary>
/// One tool of the catalog (docs/23 §4): a C# record input whose strict schema is generated, one authorizer row, and a read
/// through the repositories and read ports of docs/23 §4.1 step 8, with the scope from the current user, never from the input.
/// </summary>
public interface IAgentTool
{
    /// <summary>Versioned, in the Messages API's characters: <c>projects_list_mine_v1</c>.</summary>
    string Name { get; }

    AppAction Action { get; }

    Type InputType { get; }

    /// <summary>Visibility of what the input names, decided before the call is started (docs/23 §4.1 step 5).</summary>
    /// <returns>Null when the call may run.</returns>
    Task<ToolDenial?> CheckAsync(object input, CancellationToken cancellationToken);

    /// <returns>A DTO projection, never raw Azure JSON; the dispatcher curates it.</returns>
    Task<object> RunAsync(object input, CancellationToken cancellationToken);

    /// <summary>What the dispatcher calls: a tool about the conversation's own draft reads <paramref name="scope"/>.</summary>
    Task<ToolDenial?> CheckAsync(object input, ToolScope scope, CancellationToken cancellationToken) => CheckAsync(input, cancellationToken);

    Task<object> RunAsync(object input, ToolScope scope, CancellationToken cancellationToken) => RunAsync(input, cancellationToken);
}

/// <summary>The call's conversation and person, from the ticket (docs/23 §3), never from the tool's input.</summary>
public sealed record ToolScope(int ConversationId, int UserId);

/// <summary>
/// A <c>drafts_*</c> tool that changes the conversation's draft: <see cref="IAgentTool.RunAsync(object, ToolScope, CancellationToken)"/>
/// checks outside any transaction and returns what to write; <see cref="WriteAsync"/> writes it inside the transaction that also
/// stores the call's result row, so a resumed turn never applies it twice (docs/23 §4.1 step 10).
/// </summary>
public interface IAgentDraftTool : IAgentTool
{
    /// <returns>The tool's result DTO; the dispatcher curates it.</returns>
    Task<object> WriteAsync(object prepared, ToolScope scope, CancellationToken cancellationToken);
}

/// <summary>A tool that needs the call's conversation.</summary>
public abstract class ConversationTool<TInput> : IAgentTool
    where TInput : class
{
    public abstract string Name { get; }

    public abstract AppAction Action { get; }

    public Type InputType => typeof(TInput);

    public Task<ToolDenial?> CheckAsync(object input, CancellationToken cancellationToken) => throw new InvalidOperationException($"{Name} needs the call's conversation.");

    public Task<object> RunAsync(object input, CancellationToken cancellationToken) => throw new InvalidOperationException($"{Name} needs the call's conversation.");

    public Task<ToolDenial?> CheckAsync(object input, ToolScope scope, CancellationToken cancellationToken) => CheckAsync((TInput)input, scope, cancellationToken);

    public async Task<object> RunAsync(object input, ToolScope scope, CancellationToken cancellationToken) => await RunAsync((TInput)input, scope, cancellationToken).ConfigureAwait(false);

    protected virtual Task<ToolDenial?> CheckAsync(TInput input, ToolScope scope, CancellationToken cancellationToken) => Task.FromResult<ToolDenial?>(null);

    protected abstract Task<object> RunAsync(TInput input, ToolScope scope, CancellationToken cancellationToken);
}

/// <summary>What the catalog knows of a tool before any scope exists: the host checks it at start (docs/23 §4.2).</summary>
public interface IAgentToolDescription
{
    static abstract string ToolName { get; }

    static abstract AppAction ToolAction { get; }

    /// <summary>What the model reads about the tool: what it returns, and what its result does not say.</summary>
    static abstract string ToolDescription { get; }
}

/// <summary>A tool as the catalog lists it, registered with the tool by <see cref="AgentToolServices.AddAgentTool{TTool, TInput}"/>.</summary>
public sealed record AgentToolRegistration(string Name, AppAction Action, Type InputType, string Description);

public static class AgentToolServices
{
    /// <summary>The catalog's tools as the Agents host lists them to the model; the Web host registers the same ones with their services.</summary>
    public static IReadOnlyList<AgentToolRegistration> Catalog { get; } =
    [
        Registration<ProjectsListMineTool, NoInput>(),
        Registration<BlueprintsListTool, NoInput>(),
        Registration<InventoryListResourcesTool, ListResourcesInput>(),
        Registration<InventoryGetResourceTool, GetResourceInput>(),
        Registration<InventoryResolveNamesTool, ResolveNamesInput>(),
        Registration<InventoryCompareEnvironmentsTool, CompareEnvironmentsInput>(),
        Registration<DraftsGetTool, NoInput>(),
        Registration<DraftsExplainFindingTool, ExplainFindingInput>(),
        Registration<StoragePrivateDraftTool, DraftProposeInput<StoragePrivateParameters>>(),
        Registration<AppServicePrivateDraftTool, DraftProposeInput<AppServicePrivateParameters>>(),
        Registration<SqlDatabasePrivateDraftTool, DraftProposeInput<SqlDatabasePrivateParameters>>(),
        Registration<KeyVaultPrivateDraftTool, DraftProposeInput<KeyVaultPrivateParameters>>(),
    ];

    public static IServiceCollection AddCatalogTools(this IServiceCollection services) =>
        services
            .AddAgentTool<ProjectsListMineTool, NoInput>()
            .AddAgentTool<BlueprintsListTool, NoInput>()
            .AddAgentTool<InventoryListResourcesTool, ListResourcesInput>()
            .AddAgentTool<InventoryGetResourceTool, GetResourceInput>()
            .AddAgentTool<InventoryResolveNamesTool, ResolveNamesInput>()
            .AddAgentTool<InventoryCompareEnvironmentsTool, CompareEnvironmentsInput>()
            .AddAgentTool<DraftsGetTool, NoInput>()
            .AddAgentTool<DraftsExplainFindingTool, ExplainFindingInput>()
            .AddAgentTool<StoragePrivateDraftTool, DraftProposeInput<StoragePrivateParameters>>()
            .AddAgentTool<AppServicePrivateDraftTool, DraftProposeInput<AppServicePrivateParameters>>()
            .AddAgentTool<SqlDatabasePrivateDraftTool, DraftProposeInput<SqlDatabasePrivateParameters>>()
            .AddAgentTool<KeyVaultPrivateDraftTool, DraftProposeInput<KeyVaultPrivateParameters>>();

    /// <summary>The tool, Scoped as the services it reads, and its registration, a Singleton the catalog reads at start.</summary>
    public static IServiceCollection AddAgentTool<TTool, TInput>(this IServiceCollection services)
        where TTool : class, IAgentTool, IAgentToolDescription
        where TInput : class
    {
        services.AddScoped<IAgentTool, TTool>();
        return services.AddSingleton(Registration<TTool, TInput>());
    }

    public static AgentToolRegistration Registration<TTool, TInput>()
        where TTool : class, IAgentTool, IAgentToolDescription
        where TInput : class =>
        new(TTool.ToolName, TTool.ToolAction, typeof(TInput), TTool.ToolDescription);
}

/// <summary>An input with no fields.</summary>
public sealed record NoInput;

public abstract class AgentTool<TInput> : IAgentTool
    where TInput : class
{
    public abstract string Name { get; }

    public abstract AppAction Action { get; }

    public Type InputType => typeof(TInput);

    public Task<ToolDenial?> CheckAsync(object input, CancellationToken cancellationToken) => CheckAsync((TInput)input, cancellationToken);

    public async Task<object> RunAsync(object input, CancellationToken cancellationToken) => await RunAsync((TInput)input, cancellationToken).ConfigureAwait(false);

    protected virtual Task<ToolDenial?> CheckAsync(TInput input, CancellationToken cancellationToken) => Task.FromResult<ToolDenial?>(null);

    protected abstract Task<object> RunAsync(TInput input, CancellationToken cancellationToken);
}

/// <summary>Azure text as a tool result gives it (docs/23 §4.3): cut to its limit, saying how much was cut.</summary>
public static class ToolText
{
    public const int TagKeyMaxLength = 64;
    public const int TagValueMaxLength = 128;
    public const int MaxTags = 15;

    public static string Cut(string value, int maxLength)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Length <= maxLength ? value : $"{value[..maxLength]}…[truncated {value.Length - maxLength}]";
    }
}

internal static class ToolJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() };

    /// <summary>Refuses unknown fields and missing or null required ones, as the strict schema does.</summary>
    public static JsonSerializerOptions InputOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
    };
}
