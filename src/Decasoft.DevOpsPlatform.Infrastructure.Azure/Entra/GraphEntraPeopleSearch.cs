using System.Net.Http.Headers;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Security;
using global::Azure.Core;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Entra;

/// <summary>
/// Searches users through Graph <c>GET /users?$search</c> (User.Read.All). The term travels only in the request's query, which
/// .NET 9+ replaces with <c>*</c> in HttpClient logs, events and traces; nothing here logs it or puts it in an exception.
/// </summary>
internal sealed class GraphEntraPeopleSearch(HttpClient http, Lazy<TokenCredential> credential, TimeProvider time) : IEntraPeopleSearch
{
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private static readonly string[] Scopes = ["https://graph.microsoft.com/.default"];

    public async Task<IReadOnlyList<EntraPerson>> SearchAsync(string term, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(term);

        var clause = Uri.EscapeDataString(Clause(term));
        var uri = new Uri(GraphEntraDirectory.GraphRoot, $"users?$search={clause}&$top={IEntraPeopleSearch.MaxResults}&$select=id,displayName,mail,userPrincipalName");

        using var timeout = new CancellationTokenSource(Timeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        string token;
        try
        {
            token = (await credential.Value.GetTokenAsync(new TokenRequestContext(Scopes), linked.Token).ConfigureAwait(false)).Token;
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new EntraDirectoryException(EntraDirectoryFailure.NoAnswer, innerException: error);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("ConsistencyLevel", "eventual");
        try
        {
            using var response = await http.SendAsync(request, linked.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                // Never the body: Graph's error text can repeat the term or name people.
                throw new EntraDirectoryException(EntraDirectoryFailure.ErrorStatus, (int)response.StatusCode);
            }

            var body = await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
            await using (body.ConfigureAwait(false))
            {
                using var answer = await JsonDocument.ParseAsync(body, cancellationToken: linked.Token).ConfigureAwait(false);
                return Read(answer.RootElement);
            }
        }
        catch (JsonException error)
        {
            throw new EntraDirectoryException(EntraDirectoryFailure.UnreadableAnswer, innerException: error);
        }
        catch (Exception error) when (error is not EntraDirectoryException && !cancellationToken.IsCancellationRequested)
        {
            // The timeout above, and the resilience handler's own timeout and circuit breaker, throw their own types.
            throw new EntraDirectoryException(EntraDirectoryFailure.NoAnswer, innerException: error);
        }
    }

    // Graph's $search clause syntax: a double quote or backslash inside the quotes is escaped with a backslash; the whole value
    // is then URL-encoded, so the term can't close its clause or start another query parameter.
    private static string Clause(string term)
    {
        var escaped = term.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
        return $"\"displayName:{escaped}\" OR \"mail:{escaped}\"";
    }

    private static List<EntraPerson> Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
        {
            throw Unreadable();
        }

        var people = new List<EntraPerson>();
        foreach (var item in value.EnumerateArray())
        {
            if (people.Count == IEntraPeopleSearch.MaxResults)
            {
                break;
            }

            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String
                || !Guid.TryParse(id.GetString(), out var objectId) || objectId == Guid.Empty)
            {
                throw Unreadable();
            }

            people.Add(new EntraPerson(objectId, OptionalText(item, "displayName"), OptionalText(item, "mail"), OptionalText(item, "userPrincipalName")));
        }

        return people;
    }

    private static string? OptionalText(JsonElement item, string property) =>
        !item.TryGetProperty(property, out var text) ? null
            : text.ValueKind switch
            {
                JsonValueKind.String => text.GetString(),
                JsonValueKind.Null => null,
                _ => throw Unreadable(),
            };

    private static EntraDirectoryException Unreadable() => new(EntraDirectoryFailure.UnreadableAnswer);
}
