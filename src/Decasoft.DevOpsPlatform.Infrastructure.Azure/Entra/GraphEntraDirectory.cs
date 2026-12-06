using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Security;
using global::Azure.Core;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Entra;

/// <summary>Any answer it can't fully read is a failure, never "no role": a lenient read would sign people out wrongly.</summary>
internal sealed class GraphEntraDirectory(HttpClient http, Lazy<TokenCredential> credential) : IEntraDirectory
{
    public static readonly Uri GraphRoot = new("https://graph.microsoft.com/v1.0/");

    // appRoleAssignedTo lists every assignment on the app, 999 a page; more than this many pages is an answer to distrust.
    internal const int MaxAssignmentPages = 10;

    private static readonly string[] Scopes = ["https://graph.microsoft.com/.default"];

    public async Task<EntraAccount?> FindAccountAsync(Guid objectId, EntraApplication application, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(application);

        var token = await GetTokenAsync(cancellationToken).ConfigureAwait(false);
        var servicePrincipal = Id(application.ServicePrincipalId);

        Dictionary<Guid, string?> roleValues;
        using (var answer = await GetAsync(new Uri(GraphRoot, $"servicePrincipals/{servicePrincipal}?$select=appId,appRoles"), token, allowNotFound: false, cancellationToken).ConfigureAwait(false))
        {
            var root = Object(answer!.RootElement);
            if (RequiredGuid(root, "appId") != application.AppId)
            {
                throw new EntraDirectoryException(EntraDirectoryFailure.OtherApplication);
            }

            roleValues = ReadEnabledRoles(root);
        }

        using (var answer = await GetAsync(new Uri(GraphRoot, $"users/{Id(objectId)}?$select=id,accountEnabled"), token, allowNotFound: true, cancellationToken).ConfigureAwait(false))
        {
            if (answer is null)
            {
                return null;
            }

            if (!Object(answer.RootElement).TryGetProperty("accountEnabled", out var enabled) || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw Unreadable();
            }

            if (!enabled.GetBoolean())
            {
                return new EntraAccount(AccountEnabled: false, []);
            }
        }

        var roleIds = await ListAssignedRoleIdsAsync(objectId, servicePrincipal, token, cancellationToken).ConfigureAwait(false);
        List<string> assigned = [.. roleIds.Select(id => roleValues.GetValueOrDefault(id)).OfType<string>()];
        return new EntraAccount(AccountEnabled: true, assigned);
    }

    private static Dictionary<Guid, string?> ReadEnabledRoles(JsonElement servicePrincipal)
    {
        var values = new Dictionary<Guid, string?>();
        foreach (var role in Items(servicePrincipal, "appRoles"))
        {
            var item = Object(role);
            var id = RequiredGuid(item, "id");
            if (!item.TryGetProperty("isEnabled", out var isEnabled) || isEnabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                || !item.TryGetProperty("value", out var value) || value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            {
                throw Unreadable();
            }

            if (isEnabled.GetBoolean())
            {
                values[id] = value.GetString();
            }
        }

        return values;
    }

    private async Task<HashSet<Guid>> ListAssignedRoleIdsAsync(Guid objectId, string servicePrincipal, string token, CancellationToken cancellationToken)
    {
        var roleIds = new HashSet<Guid>();
        // Graph refuses $filter=principalId here (400 Request_UnsupportedQuery), so the whole list is read and matched.
        Uri? next = new(GraphRoot, $"servicePrincipals/{servicePrincipal}/appRoleAssignedTo?$select=principalId,principalType,appRoleId&$top=999");
        for (var page = 0; next is not null; page++)
        {
            if (page == MaxAssignmentPages)
            {
                throw new EntraDirectoryException(EntraDirectoryFailure.TooManyAssignments);
            }

            using var answer = await GetAsync(next, token, allowNotFound: false, cancellationToken).ConfigureAwait(false);
            var root = Object(answer!.RootElement);
            foreach (var assignment in Items(root, "value"))
            {
                var item = Object(assignment);
                var principalId = RequiredGuid(item, "principalId");
                var roleId = RequiredGuid(item, "appRoleId");
                if (!item.TryGetProperty("principalType", out var type) || type.ValueKind != JsonValueKind.String)
                {
                    throw Unreadable();
                }

                // Only the account's own assignments: a group's would need group membership, which this app can't read.
                if (principalId == objectId && type.GetString() == "User")
                {
                    roleIds.Add(roleId);
                }
            }

            next = root.TryGetProperty("@odata.nextLink", out var link)
                ? link.ValueKind == JsonValueKind.String ? OnGraph(link.GetString()) : throw Unreadable()
                : null;
        }

        return roleIds;
    }

    // The link comes from the answer: following it anywhere else would hand that host the Graph token.
    private static Uri OnGraph(string? link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && string.Equals(uri.Host, GraphRoot.Host, StringComparison.OrdinalIgnoreCase)
            && uri.IsDefaultPort
            && uri.AbsolutePath.StartsWith(GraphRoot.AbsolutePath, StringComparison.Ordinal)
                ? uri
                : throw Unreadable();

    private async Task<string> GetTokenAsync(CancellationToken cancellationToken)
    {
        try
        {
            return (await credential.Value.GetTokenAsync(new TokenRequestContext(Scopes), cancellationToken).ConfigureAwait(false)).Token;
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new EntraDirectoryException(EntraDirectoryFailure.NoAnswer, innerException: error);
        }
    }

    /// <returns>Null only for a 404 when <paramref name="allowNotFound"/>.</returns>
    private async Task<JsonDocument?> GetAsync(Uri uri, string token, bool allowNotFound, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            // The resilience handler's timeout and circuit breaker throw their own types; the type is kept for the log.
            throw new EntraDirectoryException(EntraDirectoryFailure.NoAnswer, innerException: error);
        }

        using (response)
        {
            if (allowNotFound && response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                // Never the body: Graph's error text can name the account.
                throw new EntraDirectoryException(EntraDirectoryFailure.ErrorStatus, (int)response.StatusCode);
            }

            try
            {
                var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using (body.ConfigureAwait(false))
                {
                    return await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken).ConfigureAwait(false);
                }
            }
            catch (JsonException error)
            {
                throw new EntraDirectoryException(EntraDirectoryFailure.UnreadableAnswer, innerException: error);
            }
            catch (Exception error) when (error is not JsonException && !cancellationToken.IsCancellationRequested)
            {
                throw new EntraDirectoryException(EntraDirectoryFailure.NoAnswer, innerException: error);
            }
        }
    }

    private static JsonElement Object(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object ? element : throw Unreadable();

    private static JsonElement.ArrayEnumerator Items(JsonElement element, string property) =>
        element.TryGetProperty(property, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray()
            : throw Unreadable();

    private static Guid RequiredGuid(JsonElement element, string property) =>
        element.TryGetProperty(property, out var text) && text.ValueKind == JsonValueKind.String && Guid.TryParse(text.GetString(), out var value)
            ? value
            : throw Unreadable();

    private static EntraDirectoryException Unreadable() => new(EntraDirectoryFailure.UnreadableAnswer);

    private static string Id(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);
}
