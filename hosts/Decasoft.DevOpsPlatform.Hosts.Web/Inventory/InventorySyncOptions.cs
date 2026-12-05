using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Domain.Common;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web.Inventory;

/// <summary>Bound from the <c>Inventory</c> section: which resource groups to copy, and how often.</summary>
internal sealed class InventorySyncOptions
{
    public const string SectionName = "Inventory";

    /// <summary>Resource groups to scan. Empty means the job stays idle and the page says so.</summary>
    public IList<InventoryScopeOptions> ResourceGroups { get; } = [];

    /// <summary>Time between automatic scans. Each scan costs Resource Graph quota, so not less than 15 minutes.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(6);

    /// <summary>Scan once at start, so a fresh database is not empty for hours.</summary>
    public bool ScanOnStart { get; set; } = true;

    public IReadOnlyList<ResourceGroupScope> ToScopes() =>
        [.. ResourceGroups.Select(r => ResourceGroupScope.Create(r.SubscriptionId, r.ResourceGroup ?? string.Empty))];
}

internal sealed class InventoryScopeOptions
{
    public Guid SubscriptionId { get; set; }

    public string? ResourceGroup { get; set; }
}

internal sealed class InventorySyncOptionsValidator : IValidateOptions<InventorySyncOptions>
{
    public ValidateOptionsResult Validate(string? name, InventorySyncOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.Interval < TimeSpan.FromMinutes(15))
        {
            return ValidateOptionsResult.Fail("Inventory:Interval must be at least 15 minutes.");
        }

        try
        {
            _ = options.ToScopes();
        }
        catch (DomainException)
        {
            return ValidateOptionsResult.Fail("Inventory:ResourceGroups has an entry without a valid subscription ID or resource group name.");
        }

        return ValidateOptionsResult.Success;
    }
}
