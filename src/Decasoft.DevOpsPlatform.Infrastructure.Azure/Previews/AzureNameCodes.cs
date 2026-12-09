using System.Text.Json;
using Decasoft.DevOpsPlatform.Domain.Previews;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Previews;

/// <summary>
/// Azure wraps a name unique across Azure that some account already holds, this subscription's included, in
/// <c>InvalidTemplateDeployment</c>; the reason is a code in the error's details
/// (https://learn.microsoft.com/azure/azure-resource-manager/troubleshooting/error-storage-account-name).
/// </summary>
internal static class AzureNameCodes
{
    // How deep details nest is Azure's choice; past this the answer is not read further.
    private const int MaxDepth = 8;

    /// <returns>The name-taken code found in the response's error details; null when there is none or the body can't be read.</returns>
    public static string? TakenIn(BinaryData? content)
    {
        if (content is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(content);
            return document.RootElement.TryGetProperty("error", out var error) ? Find(error, 0) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Find(JsonElement error, int depth)
    {
        if (error.ValueKind != JsonValueKind.Object || depth > MaxDepth)
        {
            return null;
        }

        if (error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String
            && AzureErrorCodes.NameTakenCodes.FirstOrDefault(taken => string.Equals(code.GetString(), taken, StringComparison.OrdinalIgnoreCase)) is { } found)
        {
            return found;
        }

        return error.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array
            ? details.EnumerateArray().Select(detail => Find(detail, depth + 1)).FirstOrDefault(found => found is not null)
            : null;
    }
}
