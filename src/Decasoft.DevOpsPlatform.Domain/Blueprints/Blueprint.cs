using System.Security.Cryptography;
using System.Text;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Projects;

namespace Decasoft.DevOpsPlatform.Domain.Blueprints;

public sealed record ResourceTypeVersion(string ResourceType, string ApiVersion);

/// <summary>A kind of Azure resource whose name is unique across Azure, not only in its resource group.</summary>
public enum GlobalNameKind
{
    StorageAccount = 1,
    WebApp = 2,
    SqlServer = 3,
    KeyVault = 4,
}

/// <summary>What the template gate lets one blueprint's template hold (docs/10, "Template guard allow-list").</summary>
public sealed class TemplateAllowList(
    IReadOnlyList<ResourceTypeVersion> resources,
    IReadOnlyList<Guid> roleDefinitionIds,
    IReadOnlyList<string>? resourceReadFunctions = null)
{
    public IReadOnlyList<ResourceTypeVersion> Resources { get; } = resources ?? throw new ArgumentNullException(nameof(resources));

    public IReadOnlyList<Guid> RoleDefinitionIds { get; } = roleDefinitionIds ?? throw new ArgumentNullException(nameof(roleDefinitionIds));

    /// <summary>The <c>list*</c>, <c>reference</c> or <c>references</c> functions a resource may call, each by its exact name; never an output.</summary>
    public IReadOnlyList<string> ResourceReadFunctions { get; } = resourceReadFunctions ?? [];
}

/// <summary>
/// A golden-path template the platform fills from typed parameters. Its Bicep source and the ARM JSON compiled from it with
/// the pinned Bicep version are embedded in this assembly; nothing is compiled at run time.
/// </summary>
public sealed class Blueprint
{
    internal const string ResourcePrefix = "Blueprints/";

    private static readonly StackSettings DeleteRemoved = new(ActionOnUnmanage.DeleteResources, DenySettingsMode.None);

    internal Blueprint()
    {
    }

    public required string Key { get; init; }

    public required int Version { get; init; }

    public required string Title { get; init; }

    public required IReadOnlyList<EnvironmentKind> EnvironmentKinds { get; init; }

    /// <summary>What the requester fills; the template's other parameters are <see cref="PlatformParameters"/>.</summary>
    public required IReadOnlyList<BlueprintField> Fields { get; init; }

    /// <summary>The <see cref="TextField"/> whose value names the instance: its stack is <c>stack-&lt;project&gt;.e&lt;environment ID&gt;.&lt;blueprint&gt;.&lt;value&gt;</c> (docs/06).</summary>
    public required string InstanceField { get; init; }

    /// <summary>Set when the instance names a resource whose name is unique across Azure: it is checked before a request is created.</summary>
    public GlobalNameKind? GlobalInstanceName { get; init; }

    /// <summary>
    /// The <see cref="TextField"/>s a new version of a request keeps, as it keeps the instance: each names a resource the stack
    /// manages, which another value would replace.
    /// </summary>
    public IReadOnlyList<string> KeptFields { get; init; } = [];

    /// <summary>
    /// The only resource types the stack may delete once a new version no longer has them; a preview that would delete any
    /// other fails. Empty, the stack detaches what it no longer has and never deletes (docs/06).
    /// </summary>
    public IReadOnlyList<string> DeletedWhenRemoved { get; init; } = [];

    public StackSettings StackSettings => DeletedWhenRemoved.Count == 0 ? StackSettings.Default : DeleteRemoved;

    public required TemplateAllowList AllowList { get; init; }

    /// <summary>Lower-case hex SHA-256 of the embedded compiled template.</summary>
    public required string TemplateSha256 { get; init; }

    public string BicepResourceName => $"{ResourcePrefix}{Key}.v{Version}.bicep";

    public string TemplateResourceName => $"{ResourcePrefix}{Key}.v{Version}.json";

    public bool AllowsEnvironment(EnvironmentKind kind) => EnvironmentKinds.Contains(kind);

    public string ReadBicep() => Encoding.UTF8.GetString(ReadResource(BicepResourceName));

    public string ReadTemplateJson()
    {
        var bytes = ReadResource(TemplateResourceName);
        return string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), TemplateSha256, StringComparison.Ordinal)
            ? Encoding.UTF8.GetString(bytes)
            : throw new InvalidOperationException($"The compiled template of {Key} v{Version} does not match its recorded SHA-256.");
    }

    internal static byte[] ReadResource(string resourceName)
    {
        using var stream = typeof(Blueprint).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The embedded file {resourceName} is missing.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
