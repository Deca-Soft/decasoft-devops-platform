using System.Security.Cryptography;
using System.Text;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Inventory;

/// <summary>
/// Written only by the sync job, so it has no user audit columns. The resource ID (up to 2048 characters) is over
/// SQL Server's 1700-byte index key limit, so uniqueness is enforced on <see cref="ResourceIdHash"/>.
/// </summary>
public sealed class InventoryItem
{
    public const int ResourceIdMaxLength = 2048;
    public const int ResourceIdHashLength = 32;
    public const int ResourceGroupMaxLength = 90;
    public const int NameMaxLength = 512;
    public const int TypeMaxLength = 256;
    public const int LocationMaxLength = 64;
    public const int GroupsMaxCount = 1000;
    public const int TypesMaxCount = 200;

    private InventoryItem()
    {
    }

    public int Id { get; private set; }

    public string ResourceId { get; private set; } = string.Empty;

    public byte[] ResourceIdHash { get; private set; } = [];

    public Guid SubscriptionId { get; private set; }

    public string ResourceGroup { get; private set; } = string.Empty;

    /// <summary><see cref="ResourceGroupNames.KeyOf"/> of <see cref="ResourceGroup"/>: every match by group compares this.</summary>
    public string ResourceGroupKey { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    public string Type { get; private set; } = string.Empty;

    public string Location { get; private set; } = string.Empty;

    /// <summary>Untrusted text from Azure: never used to decide access.</summary>
    public string TagsJson { get; private set; } = "{}";

    public DateTimeOffset FirstSeenAtUtc { get; private set; }

    public DateTimeOffset LastSeenAtUtc { get; private set; }

    /// <summary>When a scan completes, rows of its resource group with an older value are deleted.</summary>
    public int LastScanId { get; private set; }

    public static InventoryItem Create(
        string resourceId,
        Guid subscriptionId,
        string resourceGroup,
        string name,
        string type,
        string location,
        string tagsJson,
        int scanId,
        DateTimeOffset seenAtUtc)
    {
        var item = new InventoryItem
        {
            ResourceId = Required(resourceId, ResourceIdMaxLength, nameof(resourceId)),
            ResourceIdHash = HashResourceId(resourceId),
            SubscriptionId = subscriptionId,
            ResourceGroup = Required(resourceGroup, ResourceGroupMaxLength, nameof(resourceGroup)),
            ResourceGroupKey = ResourceGroupNames.KeyOf(resourceGroup),
            FirstSeenAtUtc = seenAtUtc.ToUniversalTime(),
        };
        item.Refresh(name, type, location, tagsJson, scanId, seenAtUtc);
        return item;
    }

    public void Refresh(string name, string type, string location, string tagsJson, int scanId, DateTimeOffset seenAtUtc)
    {
        if (scanId <= 0)
        {
            throw new DomainException("inventory.scan_required", DomainErrorKind.Validation, "An inventory item is always written by a scan.");
        }

        // Validate everything before changing anything: a rejected refresh leaves the row exactly as it was.
        var validName = Required(name, NameMaxLength, nameof(name));
        var validType = Required(type, TypeMaxLength, nameof(type));
        var validLocation = Optional(location, LocationMaxLength, nameof(location));

        // Rewritten whenever a scan writes the row, so a row whose key an earlier rule computed heals.
        ResourceGroupKey = ResourceGroupNames.KeyOf(ResourceGroup);

        // An older overlapping scan never takes the row back, so the newer scan's completion still sees it. Two scans load the
        // row at once only within the job lease's limits (docs/17 "Job lease"): one run writes at a time, one group at a time.
        if (scanId < LastScanId)
        {
            return;
        }

        Name = validName;
        Type = validType;
        Location = validLocation;
        TagsJson = string.IsNullOrWhiteSpace(tagsJson) ? "{}" : tagsJson;
        LastScanId = scanId;
        LastSeenAtUtc = seenAtUtc.ToUniversalTime();
    }

    /// <summary>
    /// For a resource Azure reports with values this row can't hold: keep the last good values, but record that
    /// the scan saw it, so it isn't deleted.
    /// </summary>
    public void MarkSeen(int scanId, DateTimeOffset seenAtUtc)
    {
        if (scanId <= 0)
        {
            throw new DomainException("inventory.scan_required", DomainErrorKind.Validation, "An inventory item is always written by a scan.");
        }

        ResourceGroupKey = ResourceGroupNames.KeyOf(ResourceGroup);
        if (scanId < LastScanId)
        {
            return;
        }

        LastScanId = scanId;
        LastSeenAtUtc = seenAtUtc.ToUniversalTime();
    }

    // Lower-cased first: Azure resource IDs ignore case.
    public static byte[] HashResourceId(string resourceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceId);
        return SHA256.HashData(Encoding.UTF8.GetBytes(resourceId.ToLowerInvariant()));
    }

    private static string Required(string value, int maxLength, string field)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maxLength)
        {
            throw new DomainException("inventory.field_invalid", DomainErrorKind.Validation, $"The inventory field '{field}' is missing or too long.");
        }

        return value;
    }

    private static string Optional(string? value, int maxLength, string field)
    {
        if (value is not null && value.Length > maxLength)
        {
            throw new DomainException("inventory.field_invalid", DomainErrorKind.Validation, $"The inventory field '{field}' is too long.");
        }

        return value ?? string.Empty;
    }
}
