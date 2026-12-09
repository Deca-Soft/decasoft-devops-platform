namespace Decasoft.DevOpsPlatform.Domain.Previews;

/// <summary>Azure's own error codes the platform reads beyond showing them.</summary>
public static class AzureErrorCodes
{
    /// <summary>A storage account name some Azure account holds, this subscription's included: names are unique across Azure.</summary>
    public const string NameTaken = "StorageAccountAlreadyTaken";

    /// <summary>
    /// A key vault name some Azure account holds, or a soft-deleted vault still keeps
    /// (https://learn.microsoft.com/azure/key-vault/general/common-error-codes). Learn names no such code for App Service or SQL
    /// servers: their names are checked before a request is created.
    /// </summary>
    public const string VaultNameTaken = "VaultAlreadyExists";

    public static IReadOnlyList<string> NameTakenCodes { get; } = [NameTaken, VaultNameTaken];

    public static bool IsNameTaken(string? code) => code is not null && NameTakenCodes.Contains(code, StringComparer.OrdinalIgnoreCase);
}
