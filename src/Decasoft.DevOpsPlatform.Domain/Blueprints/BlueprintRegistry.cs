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
        AllowList = new(
            [
                new("Microsoft.Web/serverfarms", "2025-03-01"),
                new("Microsoft.Web/sites", "2025-03-01"),
                new("Microsoft.Web/sites/basicPublishingCredentialsPolicies", "2025-03-01"),
            ],
            []),
        TemplateSha256 = "ed58b1d317c6a9699ab03f84b75b50bd1c73734951c8cbd8f811e1432021f6c7",
    };

    public static IReadOnlyList<Blueprint> All { get; } = [StoragePrivate, AppServicePrivate];

    public static Blueprint? Find(string key, int version) =>
        All.FirstOrDefault(blueprint => string.Equals(blueprint.Key, key, StringComparison.Ordinal) && blueprint.Version == version);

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
