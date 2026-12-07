using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web.Inventory;

internal sealed class InventorySyncOptions
{
    public const string SectionName = "Inventory";

    // Scanned besides every project environment's group; may stay empty.
    public IList<InventoryScopeOptions> ResourceGroups { get; } = [];

    // Each scan costs Resource Graph quota, hence the 15-minute minimum.
    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(6);

    public bool ScanOnStart { get; set; } = true;

    // The page reads only each group's newest records; a month of history is kept to see when a group began failing.
    public TimeSpan ScanRetention { get; set; } = TimeSpan.FromDays(30);

    // How long another process waits for a run whose process died; every write of a run must end within half of it.
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(5);

    public TimeSpan LeaseRenewAfter { get; set; } = TimeSpan.FromMinutes(1);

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

        if (options.ScanRetention < InventoryRetention.MinimumKeep)
        {
            return ValidateOptionsResult.Fail("Inventory:ScanRetention must be at least 1 day.");
        }

        if (options.ScanRetention > InventoryRetention.MaximumKeep)
        {
            return ValidateOptionsResult.Fail("Inventory:ScanRetention must be at most 3650 days.");
        }

        if (options.LeaseDuration < JobLeaseTiming.MinimumDuration || options.LeaseDuration > JobLeaseTiming.MaximumDuration)
        {
            return ValidateOptionsResult.Fail("Inventory:LeaseDuration must be from 1 minute to 1 day.");
        }

        if (options.LeaseRenewAfter < JobLeaseTiming.MinimumRenewAfter || options.LeaseRenewAfter > options.LeaseDuration / 2)
        {
            return ValidateOptionsResult.Fail("Inventory:LeaseRenewAfter must be at least 5 seconds and at most half of Inventory:LeaseDuration.");
        }

        IReadOnlyList<ResourceGroupScope> scopes;
        try
        {
            scopes = options.ToScopes();
        }
        catch (DomainException)
        {
            return ValidateOptionsResult.Fail("Inventory:ResourceGroups has an entry without a valid subscription ID or resource group name.");
        }

        // Azure resource group names ignore case, so "rg-a" and "RG-A" in one subscription are the same group.
        var repeated = scopes
            .GroupBy(s => (s.SubscriptionId, Name: ResourceGroupNames.KeyOf(s.ResourceGroupName)))
            .FirstOrDefault(g => g.Count() > 1);
        if (repeated is not null)
        {
            return ValidateOptionsResult.Fail(
                $"Inventory:ResourceGroups lists resource group {repeated.First().ResourceGroupName} of subscription {repeated.Key.SubscriptionId} more than once (names ignore case); list each group once.");
        }

        return ValidateOptionsResult.Success;
    }
}
