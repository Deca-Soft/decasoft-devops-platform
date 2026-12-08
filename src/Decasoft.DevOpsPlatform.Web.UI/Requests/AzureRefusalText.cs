namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

/// <summary>
/// A refusal for a permission the platform's identity lacks: new parameters can't fix it, an Admin grants the preview role on the
/// group (docs/22). Azure's code is shown as a code only.
/// </summary>
public static class AzureRefusalText
{
    private static readonly HashSet<string> MissingPermissionCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "AuthorizationFailed",
        "LinkedAuthorizationFailed",
        "LinkedAccessCheckFailed",
    };

    public static bool IsMissingPermission(string? azureErrorCode) => azureErrorCode is not null && MissingPermissionCodes.Contains(azureErrorCode);

    /// <returns>Lower case first, to follow a colon; <see cref="Sentence"/> starts a sentence.</returns>
    public static string MissingPermission(string azureErrorCode) =>
        $"the platform's Azure identity has no access to this resource group ({azureErrorCode}). An Admin must grant it the preview role there.";

    public static string Sentence(string azureErrorCode) => "T" + MissingPermission(azureErrorCode)[1..];
}
