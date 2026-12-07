using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Application.Azure;

/// <summary>
/// One Azure resource group the platform reads or previews. Always valid once created:
/// the subscription is a GUID and the name follows Azure's resource group rules, so it can be
/// placed in a Resource Graph query without escaping (no quotes can get in).
/// </summary>
public sealed partial record ResourceGroupScope
{
    private ResourceGroupScope(Guid subscriptionId, string resourceGroupName)
    {
        SubscriptionId = subscriptionId;
        ResourceGroupName = resourceGroupName;
    }

    public Guid SubscriptionId { get; }

    public string ResourceGroupName { get; }

    /// <summary>
    /// Azure rule: 1 to 90 characters; letters, digits, underscores, hyphens, periods and parentheses;
    /// can't end in a period (https://learn.microsoft.com/azure/azure-resource-manager/management/resource-name-rules#microsoftresources).
    /// </summary>
    public static ResourceGroupScope Create(Guid subscriptionId, string resourceGroupName)
    {
        if (subscriptionId == Guid.Empty)
        {
            throw new DomainException("scope.subscription_required", DomainErrorKind.Validation, "A subscription is required.");
        }

        if (string.IsNullOrEmpty(resourceGroupName) || !ResourceGroupNamePattern().IsMatch(resourceGroupName))
        {
            throw new DomainException("scope.resource_group_invalid", DomainErrorKind.Validation, "The resource group name isn't valid.");
        }

        return new ResourceGroupScope(subscriptionId, resourceGroupName);
    }

    [GeneratedRegex(@"\A[\p{L}\p{Nd}_\-\.\(\)]{0,89}[\p{L}\p{Nd}_\-\(\)]\z", RegexOptions.CultureInvariant)]
    private static partial Regex ResourceGroupNamePattern();
}
