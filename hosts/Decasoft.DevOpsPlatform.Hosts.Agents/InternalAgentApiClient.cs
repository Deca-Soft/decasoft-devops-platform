using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Conversations;

namespace Decasoft.DevOpsPlatform.Hosts.Agents;

internal sealed record ReviewerOffer(string ReviewerRole, string PromptVersion, int PromptBytes);

internal sealed record ClaimBody(Guid ClaimKey, string PromptVersion, int PromptBytes, string? FallbackModels, IReadOnlyList<ReviewerOffer>? Reviewers = null);

internal sealed record ContextMessage(int Sequence, string Role, string Origin, string ContentJson);

internal sealed record ClaimedTurn(
    int TurnId, int ConversationId, Guid LeaseOwner, DateTimeOffset LeaseExpiresAtUtc, DateTimeOffset DeadlineUtc, int Attempt, string Ticket,
    IReadOnlyList<ContextMessage> Messages, bool OlderMessages, string Kind = "Chat", string? ReviewerRole = null, string? ReviewInput = null, string? ReviewInputError = null);

internal sealed record HeartbeatAnswer(bool Renewed, bool CancelRequested);

internal sealed record ReserveAnswer(int MaxTokens, string? SystemNoticeCode, IReadOnlyList<ContextMessage> Messages, bool MoreMessages);

internal sealed record CompleteBody(string Role, JsonElement Content, JsonElement? Usage, string? StopReason, string? ServedModel);

internal sealed record CompleteAnswer(int Sequence, bool Withheld, string? Code);

internal sealed record ToolCallAnswer(string Content, bool IsError);

internal sealed record FinishBody(string Outcome, string? ErrorCode, string? RefusalCategory);

internal sealed record FinishAnswer(string Status, string? ErrorCode);

internal sealed record RefusalBody(string? Code);

/// <summary>The Web host refused the call with a stable code (docs/23 §3, §4.1).</summary>
internal sealed class InternalApiRefusalException(HttpStatusCode status, string code)
    : Exception($"The Internal Agent API refused the call: {(int)status} {code}.")
{
    public HttpStatusCode Status { get; } = status;

    public string Code { get; } = code;
}

/// <summary>
/// The Web host's Internal Agent API (docs/23 §3, §6.2, §8 "HTTP clients"): every call with this host's token, every call
/// after claim with the turn's ticket. Calls idempotent by key are tried again on a transport failure or a 5xx; claim never
/// is, since its claim key makes the next poll answer a lost lease again.
/// </summary>
internal sealed class InternalAgentApiClient(HttpClient http, IInternalApiToken token)
{
    public const string TicketHeader = "Agent-Ticket";

    public static readonly TimeSpan ClaimTimeout = TimeSpan.FromSeconds(35);

    public static readonly TimeSpan ToolCallTimeout = AgentLimits.ToolCallClientTimeout;

    public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(10);

    private const int Retries = 2;

    private const string Root = "internal/v1/agent/turns";

    /// <returns>Null when no turn was waiting.</returns>
    public async Task<ClaimedTurn?> ClaimAsync(ClaimBody body, CancellationToken cancellationToken)
    {
        using var response = await SendOnceAsync(HttpMethod.Post, $"{Root}/claim", ticket: null, body, ClaimTimeout, cancellationToken).ConfigureAwait(false);
        return response.StatusCode == HttpStatusCode.NoContent ? null : await ReadAsync<ClaimedTurn>(response, cancellationToken).ConfigureAwait(false);
    }

    public Task<HeartbeatAnswer> HeartbeatAsync(ClaimedTurn turn, CancellationToken cancellationToken) =>
        CallAsync<HeartbeatAnswer>($"{Root}/{turn.TurnId}/heartbeat", turn.Ticket, body: null, CallTimeout, cancellationToken);

    public Task<ReserveAnswer> ReserveAsync(ClaimedTurn turn, int sequence, int attempt, int afterSequence, CancellationToken cancellationToken) =>
        CallAsync<ReserveAnswer>($"{Root}/{turn.TurnId}/model-calls/{sequence}/{attempt}/reserve", turn.Ticket, new { afterSequence }, CallTimeout, cancellationToken);

    public Task<CompleteAnswer> CompleteAsync(ClaimedTurn turn, int sequence, int attempt, CompleteBody body, CancellationToken cancellationToken) =>
        CallAsync<CompleteAnswer>($"{Root}/{turn.TurnId}/model-calls/{sequence}/{attempt}/complete", turn.Ticket, body, CallTimeout, cancellationToken);

    public Task<ToolCallAnswer> CallToolAsync(ClaimedTurn turn, string toolUseId, CancellationToken cancellationToken) =>
        CallAsync<ToolCallAnswer>($"{Root}/{turn.TurnId}/tool-calls/{Uri.EscapeDataString(toolUseId)}", turn.Ticket, body: null, ToolCallTimeout, cancellationToken);

    public Task<FinishAnswer> FinishAsync(ClaimedTurn turn, FinishBody body, CancellationToken cancellationToken) =>
        CallAsync<FinishAnswer>($"{Root}/{turn.TurnId}/finish", turn.Ticket, body, CallTimeout, cancellationToken);

    private async Task<T> CallAsync<T>(string path, string ticket, object? body, TimeSpan timeout, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var response = await SendOnceAsync(HttpMethod.Post, path, ticket, body, timeout, cancellationToken).ConfigureAwait(false);
                return await ReadAsync<T>(response, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (attempt < Retries && IsTransient(error) && !cancellationToken.IsCancellationRequested)
            {
            }
        }
    }

    private async Task<HttpResponseMessage> SendOnceAsync(HttpMethod method, string path, string? ticket, object? body, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        using var request = new HttpRequestMessage(method, path)
        {
            Content = body is null ? null : JsonContent.Create(body, body.GetType(), options: Json),
        };
        if (ticket is not null)
        {
            request.Headers.Add(TicketHeader, ticket);
        }

        try
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await token.GetAsync(deadline.Token).ConfigureAwait(false));
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, deadline.Token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return response;
            }

            using (response)
            {
                if ((int)response.StatusCode >= 500)
                {
                    throw new HttpRequestException($"The Internal Agent API answered {(int)response.StatusCode}.", inner: null, response.StatusCode);
                }

                var refusal = await TryReadAsync<RefusalBody>(response, cancellationToken).ConfigureAwait(false);
                throw new InternalApiRefusalException(response.StatusCode, refusal?.Code ?? "http." + (int)response.StatusCode);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The Internal Agent API did not answer within {timeout.TotalSeconds:0} s.");
        }
    }

    private static bool IsTransient(Exception error) => error is HttpRequestException or TimeoutException;

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken) =>
        await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken).ConfigureAwait(false)
        ?? throw new HttpRequestException("The Internal Agent API answered with no body.");

    private static async Task<T?> TryReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web);
}
