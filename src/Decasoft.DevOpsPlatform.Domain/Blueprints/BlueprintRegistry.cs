using Decasoft.DevOpsPlatform.Domain.Projects;

namespace Decasoft.DevOpsPlatform.Domain.Blueprints;

/// <summary>Every blueprint the platform can draft. A changed template is a new version, never an edit of a published one.</summary>
public static class BlueprintRegistry
{
    public const string LowerCaseLettersAndDigits = "abcdefghijklmnopqrstuvwxyz0123456789";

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

    public static IReadOnlyList<Blueprint> All { get; } = [StoragePrivate];

    public static Blueprint? Find(string key, int version) =>
        All.FirstOrDefault(blueprint => string.Equals(blueprint.Key, key, StringComparison.Ordinal) && blueprint.Version == version);
}
