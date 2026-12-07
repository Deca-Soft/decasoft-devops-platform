using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Deployments;

namespace Decasoft.DevOpsPlatform.Application.Deployments;

/// <summary>
/// What an approver approves (docs/06 "Approval bundle"). <see cref="Sha256"/> is the SHA-256 of the RFC 8785 canonical JSON
/// of <see cref="Document"/>, so a change to any field needs a new approval.
/// </summary>
public sealed class ApprovalBundle
{
    public const int CurrentSchemaVersion = 1;

    private ApprovalBundle(PreparedDeployment prepared, ResourceGroupScope scope, StackSettings settings, int generatorVersion)
    {
        BlueprintKey = prepared.Blueprint.Key;
        BlueprintVersion = prepared.Blueprint.Version;
        EnvironmentId = prepared.EnvironmentId;
        TemplateJson = prepared.TemplateJson;
        ParametersFile = prepared.ParametersFile;
        ParametersJson = prepared.ParametersJson;
        Scope = scope;
        StackName = prepared.StackName;
        Settings = settings;
        GeneratorVersion = generatorVersion;
        TemplateSha256 = Sha256Of(TemplateJson);
        ParametersSha256 = Sha256Of(ParametersFile);
        Sha256 = HashOf(Document());
    }

    public int SchemaVersion { get; } = CurrentSchemaVersion;

    public string BlueprintKey { get; }

    public int BlueprintVersion { get; }

    public int EnvironmentId { get; }

    public string TemplateJson { get; }

    public string ParametersFile { get; }

    public ResourceGroupScope Scope { get; }

    public StackName StackName { get; }

    public StackSettings Settings { get; }

    public string BicepVersion { get; } = BlueprintRegistry.BicepVersion;

    public int GeneratorVersion { get; }

    /// <summary>Lower-case hex SHA-256 of the UTF-8 bytes of <c>template.json</c>, which the scripts check before step 1.</summary>
    public string TemplateSha256 { get; }

    /// <summary>Lower-case hex SHA-256 of the UTF-8 bytes of <c>params.json</c>, which the scripts check before step 1.</summary>
    public string ParametersSha256 { get; }

    /// <summary>Lower-case hex; what an approval is bound to.</summary>
    public string Sha256 { get; }

    private string ParametersJson { get; }

    internal static ApprovalBundle Create(PreparedDeployment prepared, ResourceGroupScope scope, StackSettings settings, int generatorVersion)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(settings);
        return new ApprovalBundle(prepared, scope, settings, generatorVersion);
    }

    /// <summary>
    /// The hashed document. Canonical JSON reads numbers as doubles and drops formatting, so the file hashes are in it too:
    /// they bind the exact bytes the scripts check.
    /// </summary>
    internal JsonObject Document() => new()
    {
        ["schemaVersion"] = SchemaVersion,
        ["blueprint"] = new JsonObject { ["key"] = BlueprintKey, ["version"] = BlueprintVersion },
        ["template"] = JsonNode.Parse(TemplateJson),
        ["templateSha256"] = TemplateSha256,
        ["parameters"] = JsonNode.Parse(ParametersJson),
        ["parametersSha256"] = ParametersSha256,
        ["scope"] = new JsonObject
        {
            ["subscriptionId"] = Scope.SubscriptionId.ToString("D", CultureInfo.InvariantCulture),
            ["resourceGroup"] = Scope.ResourceGroupName,
        },
        ["environmentId"] = EnvironmentId,
        ["stackName"] = StackName.Value,
        ["actionOnUnmanage"] = StackTokens.Of(Settings.ActionOnUnmanage),
        ["denySettings"] = new JsonObject
        {
            ["mode"] = StackTokens.Of(Settings.DenySettingsMode),
            ["applyToChildScopes"] = Settings.ApplyToChildScopes,
            ["excludedPrincipals"] = new JsonArray([.. Settings.ExcludedPrincipals.Select(principal => (JsonNode?)principal.ToString("D", CultureInfo.InvariantCulture))]),
        },
        ["bicepVersion"] = BicepVersion,
        ["generatorVersion"] = GeneratorVersion,
    };

    internal static string HashOf(JsonNode document)
    {
        ArgumentNullException.ThrowIfNull(document);
        using var parsed = JsonDocument.Parse(document.ToJsonString());
        return CanonicalJson.Sha256(parsed.RootElement);
    }

    private static string Sha256Of(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
}

/// <summary>The Azure CLI and ARM spellings; the bundle and both scripts use these and nothing else.</summary>
internal static class StackTokens
{
    public static string Of(ActionOnUnmanage action) => action switch
    {
        ActionOnUnmanage.DetachAll => "detachAll",
        ActionOnUnmanage.DeleteResources => "deleteResources",
        ActionOnUnmanage.DeleteAll => "deleteAll",
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    public static string Of(DenySettingsMode mode) => mode switch
    {
        DenySettingsMode.None => "none",
        DenySettingsMode.DenyDelete => "denyDelete",
        DenySettingsMode.DenyWriteAndDelete => "denyWriteAndDelete",
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };
}
