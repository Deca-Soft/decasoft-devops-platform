namespace Decasoft.DevOpsPlatform.Domain.Previews;

/// <summary>Azure's own error codes the platform reads beyond showing them.</summary>
public static class AzureErrorCodes
{
    /// <summary>A storage account name another Azure customer holds: names are unique across Azure.</summary>
    public const string NameTaken = "StorageAccountAlreadyTaken";
}
