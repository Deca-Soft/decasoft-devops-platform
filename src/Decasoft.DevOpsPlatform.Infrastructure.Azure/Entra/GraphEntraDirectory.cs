using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Security;
using global::Azure.Core;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Entra;

/// <summary>
/// Three read-only Microsoft Graph calls, the later ones only when needed: the account
/// (<see href="https://learn.microsoft.com/graph/api/user-get">user-get</see>, User.Read.All), its app role assignments on the
/// service principal (<see href="https://learn.microsoft.com/graph/api/serviceprincipal-list-approleassignedto">appRoleAssignedTo</see>,
/// Application.Read.All) and the service principal's role values
/// (<see href="https://learn.microsoft.com/graph/api/serviceprincipal-get">servicePrincipal-get</see>, Application.Read.All).
/// </summary>
internal sealed class GraphEntraDirectory(HttpClient http, Lazy<TokenCredential> credential) : IEntraDirectory
{
    public static readonly Uri GraphRoot = new("https://graph.microsoft.com/v1.0/");

    // An account has at most a handful of assignments on one app; more pages than this means an answer to distrust.
    private const int MaxAssignmentPages = 10;

    private static readonly string[] Scopes = ["https://graph.microsoft.com/.default"];

    public async Task<EntraAccount?> FindAccountAsync(Guid objectId, Guid servicePrincipalId, CancellationToken cancellationToken)
    {
        var token = await GetTokenAsync(cancellationToken).ConfigureAwait(false);
        var account = Id(objectId);
        var servicePrincipal = Id(servicePrincipalId);

        using (var user = await GetAsync(new Uri(GraphRoot, $"users/{account}?$select=id,accountEnabled"), token, allowNotFound: true, cancellationToken).ConfigureAwait(false))
        {
            if (user is null)
            {
                return null;
            }

            if (!user.RootElement.TryGetProperty("accountEnabled", out var enabled) || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw new EntraDirectoryException((int)HttpStatusCode.OK);
            }

            if (!enabled.GetBoolean())
            {
                return new EntraAccount(AccountEnabled: false, []);
            }
        }

        var assignedRoleIds = await ListAssignedRoleIdsAsync(objectId, account, servicePrincipal, token, cancellationToken).ConfigureAwait(false);
        if (assignedRoleIds.Count == 0)
        {
            return new EntraAccount(AccountEnabled: true, []);
        }

        using var roles = await GetAsync(new Uri(GraphRoot, $"servicePrincipals/{servicePrincipal}?$select=appRoles"), token, allowNotFound: false, cancellationToken).ConfigureAwait(false);
        var values = new List<string>();
        foreach (var role in Items(roles!.RootElement, "appRoles"))
        {
            if (role.TryGetProperty("isEnabled", out var isEnabled) && isEnabled.ValueKind == JsonValueKind.True
                && TryGuid(role, "id", out var roleId) && assignedRoleIds.Contains(roleId)
                && role.TryGetProperty("value", out var value) && value.GetString() is { Length: > 0 } text)
            {
                values.Add(text);
            }
        }

        return new EntraAccount(AccountEnabled: true, values);
    }

    private async Task<HashSet<Guid>> ListAssignedRoleIdsAsync(Guid objectId, string account, string servicePrincipal, string token, CancellationToken cancellationToken)
    {
        var roleIds = new HashSet<Guid>();
        Uri? next = new(GraphRoot, $"servicePrincipals/{servicePrincipal}/appRoleAssignedTo?$filter=principalId eq {account}&$select=appRoleId,principalId,principalType");
        for (var page = 0; next is not null; page++)
        {
            if (page == MaxAssignmentPages)
            {
                throw new EntraDirectoryException((int)HttpStatusCode.OK);
            }

            using var answer = await GetAsync(next, token, allowNotFound: false, cancellationToken).ConfigureAwait(false);
            foreach (var assignment in Items(answer!.RootElement, "value"))
            {
                // Only the account's own assignments: a group's would need group membership, which this app can't read.
                if (TryGuid(assignment, "principalId", out var principalId) && principalId == objectId
                    && assignment.TryGetProperty("principalType", out var type) && type.GetString() == "User"
                    && TryGuid(assignment, "appRoleId", out var roleId))
                {
                    roleIds.Add(roleId);
                }
            }

            next = answer.RootElement.TryGetProperty("@odata.nextLink", out var link) ? OnGraph(link.GetString()) : null;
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
                : throw new EntraDirectoryException((int)HttpStatusCode.OK);

    private async Task<string> GetTokenAsync(CancellationToken cancellationToken)
    {
        try
        {
            return (await credential.Value.GetTokenAsync(new TokenRequestContext(Scopes), cancellationToken).ConfigureAwait(false)).Token;
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new EntraDirectoryException(statusCode: null, error);
        }
    }

    /// <returns>Null only for a 404 when <paramref name="allowNotFound"/>.</returns>
    private async Task<JsonDocument?> GetAsync(Uri uri, string token, bool allowNotFound, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (allowNotFound && response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                // Never the body: Graph's error text can name the account.
                throw new EntraDirectoryException((int)response.StatusCode);
            }

            var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (body.ConfigureAwait(false))
            {
                return await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new EntraDirectoryException(statusCode: null, error);
        }
    }

    private static JsonElement.ArrayEnumerator Items(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray()
            : throw new EntraDirectoryException((int)HttpStatusCode.OK);

    private static bool TryGuid(JsonElement element, string property, out Guid value)
    {
        value = Guid.Empty;
        return element.TryGetProperty(property, out var text) && text.ValueKind == JsonValueKind.String && Guid.TryParse(text.GetString(), out value);
    }

    private static string Id(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);
}
