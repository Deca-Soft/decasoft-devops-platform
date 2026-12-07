using Decasoft.DevOpsPlatform.Domain.Inventory;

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

public sealed record ResourceTypeOptionGroup(string Label, IReadOnlyList<ResourceTypeOption> Options);

public static class ResourceTypeLooks
{
    private const string MicrosoftPrefix = "Microsoft.";

    // Azure resource types ignore case, so "microsoft.web/sites" from one API and "Microsoft.Web/sites" from another are the same type.
    private static readonly Dictionary<string, (string Letter, ResourceTypeTone Tone)> Chips = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft.Web/sites"] = ("W", ResourceTypeTone.Web),
        ["Microsoft.Web/serverFarms"] = ("P", ResourceTypeTone.Plan),
        ["Microsoft.KeyVault/vaults"] = ("K", ResourceTypeTone.KeyVault),
        ["Microsoft.Storage/storageAccounts"] = ("S", ResourceTypeTone.Storage),
    };

    /// <summary>
    /// The Type filter's options for the types in the inventory: one group per category in the catalog's order, friendly
    /// names as text in text order, raw types as values; a name two types share carries the raw type too.
    /// </summary>
    public static IReadOnlyList<ResourceTypeOptionGroup> FilterOptionsFor(IEnumerable<string> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        var options = types.Select(type => (Type: type, Info: ResourceTypes.Of(type))).ToList();
        var shared = options.GroupBy(option => option.Info.FriendlyName, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. options
            .GroupBy(option => option.Info.Category)
            .OrderBy(group => group.Key)
            .Select(group => new ResourceTypeOptionGroup(group.Key.ToString(), [.. group
                .Select(option => new ResourceTypeOption(option.Type, shared.Contains(option.Info.FriendlyName) ? $"{option.Info.FriendlyName} ({option.Type})" : option.Info.FriendlyName))
                .OrderBy(option => option.Text, StringComparer.OrdinalIgnoreCase)
                .ThenBy(option => option.Type, StringComparer.Ordinal)]))];
    }

    public static ResourceTypeLook Of(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var (letter, tone) = Chips.TryGetValue(type, out var chip) ? chip : (ProviderLetter(type), ResourceTypeTone.Other);
        return new(letter, tone, ResourceTypes.Of(type).FriendlyName);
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
