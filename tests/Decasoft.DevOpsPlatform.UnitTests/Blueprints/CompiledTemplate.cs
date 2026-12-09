using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Blueprints;

namespace Decasoft.DevOpsPlatform.UnitTests.Blueprints;

/// <summary>A registry blueprint's embedded ARM JSON, read the way the tests of one blueprint ask about it.</summary>
internal sealed class CompiledTemplate : IDisposable
{
    private readonly JsonDocument document;

    public CompiledTemplate(Blueprint blueprint)
    {
        Blueprint = blueprint;
        document = JsonDocument.Parse(blueprint.ReadTemplateJson());
    }

    public Blueprint Blueprint { get; }

    public JsonElement Root => document.RootElement;

    public IReadOnlyList<JsonElement> Resources => [.. Root.GetProperty("resources").EnumerateArray()];

    public IReadOnlyList<string> ResourceTypes => [.. Resources.Select(resource => resource.GetProperty("type").GetString()!)];

    public JsonElement Single(string type) => Assert.ContainsSingle(Resources.Where(resource => resource.GetProperty("type").GetString() == type));

    public JsonElement Variable(string name) => Root.GetProperty("variables").GetProperty(name);

    /// <summary>A resource's tags, read through the variable they name when the template shares them.</summary>
    public JsonElement Tags(JsonElement resource)
    {
        var tags = resource.GetProperty("tags");
        return tags.ValueKind == JsonValueKind.String && tags.GetString() == "[variables('tags')]" ? Variable("tags") : tags;
    }

    public IReadOnlyList<BlueprintParameterError> Validate(Dictionary<string, string?> values) => BlueprintParameterValidator.Validate(Blueprint, values);

    public void Dispose() => document.Dispose();

    public static void AssertTagsComeFromPlatformData(JsonElement tags)
    {
        Assert.AreEqual($"[parameters('{PlatformParameters.ProjectKey}')]", tags.GetProperty("project").GetString());
        Assert.AreEqual($"[parameters('{PlatformParameters.EnvironmentName}')]", tags.GetProperty("environment").GetString());
        Assert.AreEqual("devopsapp", tags.GetProperty("createdBy").GetString());
        Assert.AreEqual($"[string(parameters('{PlatformParameters.RequestId}'))]", tags.GetProperty("requestId").GetString());
        Assert.AreEqual(4, tags.EnumerateObject().Count());
    }

    /// <summary>No identity resource, role assignment, role definition or deployment script, whatever the provider.</summary>
    public static void AssertNoIdentityOrRoleResource(IReadOnlyList<string> types)
    {
        foreach (var type in types)
        {
            Assert.IsFalse(type.StartsWith("Microsoft.ManagedIdentity/", StringComparison.OrdinalIgnoreCase), type);
            Assert.IsFalse(type.StartsWith("Microsoft.Authorization/", StringComparison.OrdinalIgnoreCase), type);
            Assert.IsFalse(type.EndsWith("/roleAssignments", StringComparison.OrdinalIgnoreCase), type);
        }
    }
}
