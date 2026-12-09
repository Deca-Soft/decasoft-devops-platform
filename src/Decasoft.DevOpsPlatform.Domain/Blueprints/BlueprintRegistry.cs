using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Projects;

namespace Decasoft.DevOpsPlatform.Domain.Blueprints;

/// <summary>Every blueprint the platform can draft. A changed template is a new version, never an edit of a published one.</summary>
public static class BlueprintRegistry
{
    public const string LowerCaseLettersAndDigits = "abcdefghijklmnopqrstuvwxyz0123456789";
    public const string LowerCaseLettersDigitsAndHyphens = LowerCaseLettersAndDigits + "-";
    public const string NoEdgeHyphenPattern = @"\A[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\z";
    public const string NoEdgeHyphenHint = "Start and end with a letter or digit.";
    public const string LettersDigitsHyphensAndUnderscores = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_";

    /// <summary>
    /// Room for every possible outbound address of an App Service app, which Learn gives no count for; under SQL's 256
    /// server firewall rules, Key Vault's 1,000 IP rules and App Service's 512 access restrictions.
    /// </summary>
    public const int MaxAllowedAddresses = 128;

    private const string GuidPattern = @"\A[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\z";

    /// <summary>The Bicep that compiled every embedded template (Templates/bicep-version.txt).</summary>
    public const string BicepVersion = "0.47.16";

    public static Blueprint StoragePrivate { get; } = new()
    {
        Key = "storage-private",
        Version = 1,
        Title = "Private storage account",
        EnvironmentKinds = [EnvironmentKind.Dev, EnvironmentKind.Test, EnvironmentKind.Prod, EnvironmentKind.Other],
        Fields =
        [
            new TextField("accountName", minLength: 3, maxLength: 24, LowerCaseLettersAndDigits, isSecuritySensitive: false),
            new ChoiceField("sku", ["Standard_LRS", "Standard_ZRS"], isSecuritySensitive: false),
        ],
        InstanceField = "accountName",
        GlobalInstanceName = GlobalNameKind.StorageAccount,
        AllowList = new([new("Microsoft.Storage/storageAccounts", "2025-06-01")], []),
        TemplateSha256 = "9dc6143041192587d5c13382f7f5f25293e33fa5f09c83a74bd8646fd5f956c3",
    };

    /// <summary>The DevopsApp Web host on F1; its app settings are the ones docs/22 lists, none of them a secret.</summary>
    public static Blueprint AppServicePrivate { get; } = new()
    {
        Key = "appservice-private",
        Version = 1,
        Title = "Private App Service web app (F1 Linux)",
        EnvironmentKinds = [EnvironmentKind.Dev, EnvironmentKind.Test, EnvironmentKind.Prod, EnvironmentKind.Other],
        Fields =
        [
            new TextField("appName", minLength: 2, maxLength: 60, LowerCaseLettersDigitsAndHyphens, isSecuritySensitive: false, NoEdgeHyphenPattern, NoEdgeHyphenHint),
            new TextField("planName", minLength: 1, maxLength: 60, LowerCaseLettersDigitsAndHyphens, isSecuritySensitive: false),
            new ChoiceField("sku", ["F1"], isSecuritySensitive: false),
            new AddressListField("allowedAddresses", MaxAllowedAddresses),
            IdentityResourceIdField("webIdentityResourceId"),
            GuidField("webIdentityClientId"),
            IdentityResourceIdField("previewIdentityResourceId"),
            GuidField("previewIdentityClientId"),
            GuidField("signInClientId"),
            GuidField("entraServicePrincipalId"),
            new TextField("sqlServerName", minLength: 1, maxLength: 63, LowerCaseLettersDigitsAndHyphens, isSecuritySensitive: false, NoEdgeHyphenPattern, NoEdgeHyphenHint),
            new TextField("sqlDatabaseName", minLength: 1, maxLength: 128, LettersDigitsHyphensAndUnderscores, isSecuritySensitive: false),
        ],
        InstanceField = "appName",
        GlobalInstanceName = GlobalNameKind.WebApp,
        KeptFields = ["planName"],
        AllowList = new(
            [
                new("Microsoft.Web/serverfarms", "2025-03-01"),
                new("Microsoft.Web/sites", "2025-03-01"),
                new("Microsoft.Web/sites/basicPublishingCredentialsPolicies", "2025-03-01"),
            ],
            []),
        TemplateSha256 = "ed58b1d317c6a9699ab03f84b75b50bd1c73734951c8cbd8f811e1432021f6c7",
    };

    /// <summary>
    /// A new logical server, Entra ID only, and one database on the free offer that pauses at its monthly limit. The server's
    /// system-assigned identity is what reads Entra ID when a service principal runs CREATE USER ... FROM EXTERNAL PROVIDER.
    /// </summary>
    public static Blueprint SqlDatabasePrivate { get; } = new()
    {
        Key = "sql-database-private",
        Version = 1,
        Title = "Private Azure SQL database (free offer, Entra ID only)",
        EnvironmentKinds = [EnvironmentKind.Dev, EnvironmentKind.Test, EnvironmentKind.Prod, EnvironmentKind.Other],
        Fields =
        [
            new TextField("serverName", minLength: 1, maxLength: 63, LowerCaseLettersDigitsAndHyphens, isSecuritySensitive: false, NoEdgeHyphenPattern, NoEdgeHyphenHint),
            new TextField("databaseName", minLength: 1, maxLength: 128, LettersDigitsHyphensAndUnderscores, isSecuritySensitive: false),
            GuidField("adminGroupObjectId"),
            new TextField("adminGroupName", minLength: 1, maxLength: 128, LettersDigitsHyphensAndUnderscores + " .", isSecuritySensitive: true),
            new AddressListField("allowedAddresses", MaxAllowedAddresses),
        ],
        InstanceField = "serverName",
        GlobalInstanceName = GlobalNameKind.SqlServer,
        KeptFields = ["databaseName"],
        DeletedWhenRemoved = ["Microsoft.Sql/servers/firewallRules"],
        AllowList = new(
            [
                new("Microsoft.Sql/servers", "2025-01-01"),
                new("Microsoft.Sql/servers/databases", "2025-01-01"),
                new("Microsoft.Sql/servers/firewallRules", "2025-01-01"),
            ],
            []),
        TemplateSha256 = "86c0bf32811d900036453c594bc4641f327c18b66be276c29db7336b4e7de382",
    };

    /// <summary>A standard vault with Azure RBAC, soft delete for 7 days and purge protection; for the Agents host, not the Web host.</summary>
    public static Blueprint KeyVaultPrivate { get; } = new()
    {
        Key = "keyvault-private",
        Version = 1,
        Title = "Private Key Vault (Azure RBAC)",
        EnvironmentKinds = [EnvironmentKind.Dev, EnvironmentKind.Test, EnvironmentKind.Prod, EnvironmentKind.Other],
        Fields =
        [
            new TextField(
                "vaultName",
                minLength: 3,
                maxLength: 24,
                LowerCaseLettersDigitsAndHyphens,
                isSecuritySensitive: false,
                @"\A[a-z](?!.*--)[a-z0-9-]*[a-z0-9]\z",
                "Start with a letter, end with a letter or digit, and never put two hyphens together."),
            new AddressListField("allowedAddresses", MaxAllowedAddresses),
        ],
        InstanceField = "vaultName",
        GlobalInstanceName = GlobalNameKind.KeyVault,
        AllowList = new([new("Microsoft.KeyVault/vaults", "2026-02-01")], []),
        TemplateSha256 = "9712c2e9f4633edb55a76cae5d9f2c715ebce44590db9f4083e691c37a05e15a",
    };

    public static IReadOnlyList<Blueprint> All { get; } = [StoragePrivate, AppServicePrivate, SqlDatabasePrivate, KeyVaultPrivate];

    public static Blueprint? Find(string key, int version) =>
        All.FirstOrDefault(blueprint => string.Equals(blueprint.Key, key, StringComparison.Ordinal) && blueprint.Version == version);

    /// <summary>The stack settings a request for the blueprint deploys with; an unknown blueprint is refused later, when it is prepared.</summary>
    public static StackSettings StackSettingsFor(string key, int version) => Find(key, version)?.StackSettings ?? StackSettings.Default;

    private static TextField GuidField(string name) =>
        new(name, minLength: 36, maxLength: 36, "0123456789abcdefABCDEF-", isSecuritySensitive: true, GuidPattern, "A GUID in the form xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx.");

    // ARM reads resource IDs ignoring case, and az prints "resourcegroups" in lower case.
    private static TextField IdentityResourceIdField(string name) =>
        new(
            name,
            minLength: 131,
            maxLength: 345,
            "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_./()",
            isSecuritySensitive: true,
            @"(?i)\A/subscriptions/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/resourceGroups/[-a-z0-9_.()]{1,90}/providers/Microsoft\.ManagedIdentity/userAssignedIdentities/[a-z0-9][a-z0-9_-]{2,127}\z",
            "The resource ID of a user-assigned managed identity: /subscriptions/<ID>/resourceGroups/<group>/providers/Microsoft.ManagedIdentity/userAssignedIdentities/<name>.");
}
