using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.Application.Conversations.Tools;

/// <param name="InputSchema">Generated from the input record: every object closed and every property required.</param>
public sealed record ToolDefinition(string Name, string Description, JsonObject InputSchema, bool Strict);

/// <summary>
/// The tools the agent may call, fixed when the host starts (docs/23 §4.2): the host refuses to start when a tool has no
/// authorizer row, shares a name, or breaks a hard prohibition.
/// </summary>
public sealed class AgentToolCatalog
{
    /// <summary>No tool may be named, or act, as any of these (docs/23 §4.2, 15 L14).</summary>
    public static readonly IReadOnlyList<string> ForbiddenWords = ["submit", "approve", "run", "settings", "role", "notify"];

    /// <summary>No input field may carry a script or a raw template.</summary>
    public static readonly IReadOnlyList<string> ForbiddenFieldWords = ["script", "template", "bicep"];

    private readonly FrozenDictionary<string, AgentToolRegistration> _tools;

    public AgentToolCatalog(IEnumerable<AgentToolRegistration> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        var all = tools.ToList();
        foreach (var tool in all)
        {
            Demand(tool);
        }

        var duplicate = all.GroupBy(t => t.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"Two tools are named {duplicate.Key}.");
        }

        _tools = all.ToFrozenDictionary(t => t.Name, StringComparer.Ordinal);
        Definitions = [.. all.OrderBy(t => t.Name, StringComparer.Ordinal).Select(t => new ToolDefinition(t.Name, t.Description, Schema(t.InputType), Strict: true))];
    }

    public IReadOnlyList<ToolDefinition> Definitions { get; }

    public AgentToolRegistration? Find(string name) => _tools.GetValueOrDefault(name);

    /// <returns>Null for an input the schema refuses: an unknown field, a missing or null required one, a wrong type.</returns>
    public static object? Parse(AgentToolRegistration tool, string inputJson)
    {
        ArgumentNullException.ThrowIfNull(tool);
        try
        {
            return JsonSerializer.Deserialize(inputJson, tool.InputType, ToolJson.InputOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static JsonObject Schema(Type inputType)
    {
        var exporter = new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = (_, node) =>
            {
                if (node is JsonObject schema && schema["properties"] is JsonObject properties)
                {
                    schema["additionalProperties"] = false;
                    schema["required"] = new JsonArray([.. properties.Select(p => (JsonNode)JsonValue.Create(p.Key))]);
                }

                return node;
            },
        };
        return (JsonObject)ToolJson.InputOptions.GetJsonSchemaAsNode(inputType, exporter);
    }

    private static void Demand(AgentToolRegistration tool)
    {
        if (!ToolIdentifiers.IsToolName(tool.Name))
        {
            throw new InvalidOperationException($"The tool name {tool.Name} is not in the Messages API's characters.");
        }

        if (!AuthorizationTable.Rows.ContainsKey(tool.Action))
        {
            throw new InvalidOperationException($"The tool {tool.Name} has no authorizer row for {tool.Action}.");
        }

        if (ForbiddenWords.Any(word => tool.Name.Split('_').Contains(word, StringComparer.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"The tool {tool.Name} is named as a forbidden action.");
        }

        var field = Fields(tool.InputType).FirstOrDefault(p => ForbiddenFieldWords.Any(word => p.Name.Contains(word, StringComparison.OrdinalIgnoreCase)));
        if (field is not null)
        {
            throw new InvalidOperationException($"The tool {tool.Name} has an input field {field.Name} that could carry a script or a raw template.");
        }
    }

    /// <summary>Every property of the input, those of its nested records included, such as a blueprint's parameters.</summary>
    public static IEnumerable<System.Reflection.PropertyInfo> Fields(Type inputType)
    {
        ArgumentNullException.ThrowIfNull(inputType);
        foreach (var property in inputType.GetProperties())
        {
            yield return property;
            var type = property.PropertyType;
            if (type.IsClass && type != typeof(string) && !typeof(System.Collections.IEnumerable).IsAssignableFrom(type))
            {
                foreach (var nested in Fields(type))
                {
                    yield return nested;
                }
            }
        }
    }
}
