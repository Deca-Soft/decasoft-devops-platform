using System.Globalization;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Azure.Changes;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Changes;

/// <summary>
/// Reads an Azure Resource Manager event in the Event Grid schema
/// (https://learn.microsoft.com/azure/event-grid/event-schema-resource-groups). Keeps only what the platform
/// stores; the token <c>claims</c> (names, e-mail) and <c>httpRequest</c> are ignored on purpose.
/// </summary>
internal static class ResourceEventParser
{
    private const string ResourceEventPrefix = "Microsoft.Resources.Resource";

    /// <returns>Null when the body is not a resource event this parser understands.</returns>
    public static ResourceChange? TryParse(BinaryData body)
    {
        ArgumentNullException.ThrowIfNull(body);

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var eventType = Text(root, "eventType");
            if (eventType is null || !eventType.StartsWith(ResourceEventPrefix, StringComparison.Ordinal)
                || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var id = Text(root, "id");
            var topic = Text(root, "topic");
            var eventTime = Text(root, "eventTime");
            var operationName = Text(data, "operationName");
            var resourceUri = Text(data, "resourceUri");
            var status = Text(data, "status");
            if (id is null || topic is null || eventTime is null || operationName is null || resourceUri is null || status is null
                || !DateTimeOffset.TryParse(eventTime, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var occurredAt))
            {
                return null;
            }

            Guid? principalId = null;
            string? principalType = null;
            if (data.TryGetProperty("authorization", out var authorization) && authorization.ValueKind == JsonValueKind.Object
                && authorization.TryGetProperty("evidence", out var evidence) && evidence.ValueKind == JsonValueKind.Object)
            {
                principalId = Guid.TryParse(Text(evidence, "principalId"), out var parsed) ? parsed : null;
                principalType = Text(evidence, "principalType");
            }

            return new ResourceChange(topic, id, eventType, operationName, resourceUri, status, occurredAt.ToUniversalTime(), principalId, principalType);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : null;
}
