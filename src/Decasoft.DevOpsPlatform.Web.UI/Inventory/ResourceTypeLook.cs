namespace Decasoft.DevOpsPlatform.Web.UI.Inventory;

public enum ResourceTypeTone
{
    Other,
    Web,
    Plan,
    KeyVault,
    Storage,
}

/// <summary>How a resource type shows in the list: a lettered chip and a name a person reads, with the raw type kept for the title.</summary>
public sealed record ResourceTypeLook(string Letter, ResourceTypeTone Tone, string FriendlyName);

public sealed record ResourceTypeOption(string Type, string Text);

public static class ResourceTypeLooks
{
    private const string MicrosoftPrefix = "Microsoft.";

    // Azure resource types ignore case, so "microsoft.web/sites" from one API and "Microsoft.Web/sites" from another are the same type.
    private static readonly Dictionary<string, ResourceTypeLook> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft.Web/sites"] = new("W", ResourceTypeTone.Web, "Web or function app"),
        ["Microsoft.Web/serverFarms"] = new("P", ResourceTypeTone.Plan, "App Service plan"),
        ["Microsoft.KeyVault/vaults"] = new("K", ResourceTypeTone.KeyVault, "Key vault"),
        ["Microsoft.Storage/storageAccounts"] = new("S", ResourceTypeTone.Storage, "Storage account"),
        ["Microsoft.EventGrid/systemTopics"] = new("E", ResourceTypeTone.Other, "Event Grid system topic"),
    };

    /// <summary>The Type filter's options for the types in the inventory: friendly name as text, raw type as value, by text.</summary>
    public static IReadOnlyList<ResourceTypeOption> FilterOptionsFor(IEnumerable<string> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        return [.. types
            .Select(type => new ResourceTypeOption(type, Of(type).FriendlyName))
            .OrderBy(option => option.Text, StringComparer.OrdinalIgnoreCase)
            .ThenBy(option => option.Type, StringComparer.Ordinal)];
    }

    public static ResourceTypeLook Of(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Known.TryGetValue(type, out var look) ? look : new(ProviderLetter(type), ResourceTypeTone.Other, type);
    }

    private static string ProviderLetter(string type)
    {
        var provider = type.Split('/', 2)[0];
        if (provider.StartsWith(MicrosoftPrefix, StringComparison.OrdinalIgnoreCase))
        {
            provider = provider[MicrosoftPrefix.Length..];
        }

        return provider.Length > 0 && char.IsLetterOrDigit(provider[0]) ? char.ToUpperInvariant(provider[0]).ToString() : "?";
    }
}
