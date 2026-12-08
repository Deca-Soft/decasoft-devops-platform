using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

internal sealed record LedgerKeyUse(string Action, int? ActorUserId);

/// <summary>
/// What a person's text must pass before anything of it is stored (docs/23 §9, §10): the character limit and the secret
/// scanner. A refusal writes its ledger row, keyed by the command, so the same Send refused twice writes one.
/// </summary>
public sealed partial class AgentMessageGate(
    ISecretScanner secrets, IAuditEntryRepository audit, IUnitOfWork unitOfWork, ICurrentUser user, AgentLimits limits, TimeProvider time, ILogger<AgentMessageGate> logger)
{
    /// <summary>Where the ledger says the refused text was going.</summary>
    public const string UserTextWhere = "user_text";

    private static readonly SecretScanRefusal ScanRefusal = new(AgentErrors.SecretBlocked, AgentErrors.MessageScanTooLong, AgentErrors.MessageScanOutOfTime);

    public AgentLimits Limits => limits;

    /// <returns>The message's <c>content</c> array as the Messages API takes it.</returns>
    /// <exception cref="Domain.Common.DomainException">
    /// <see cref="AgentErrors.MessageEmpty"/>; <see cref="AgentErrors.LimitRefused"/> over the character limit;
    /// <see cref="AgentErrors.SecretBlocked"/>, or the scan's own code when it could not finish.
    /// </exception>
    public async Task<string> CheckUserTextAsync(Guid commandKey, int? conversationId, string text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw AgentErrors.MessageEmptyError();
        }

        if (text.Length > limits.MaxMessageCharacters)
        {
            await RefuseOverLimitAsync(commandKey, conversationId, AgentErrors.MessageCharactersLimit, cancellationToken).ConfigureAwait(false);
        }

        var scan = secrets.Scan(text);
        if (ScanRefusal.CodeFor(scan) == AgentErrors.SecretBlocked)
        {
            LogSecretBlocked(logger, AgentErrors.SecretBlocked, UserTextWhere);
            int[] kinds = [.. scan.Hits.Select(hit => (int)hit.Kind)];
            await RecordAsync(
                AgentAuditEntries.SecretBlocked(LedgerKey(commandKey, AgentAuditEntries.SecretBlockedAction), user.UserId, conversationId, UserTextWhere, kinds, time.GetUtcNow()),
                cancellationToken).ConfigureAwait(false);
        }

        ScanRefusal.Demand(scan, "the message");
        return JsonSerializer.Serialize(new[] { new { type = "text", text } });
    }

    /// <summary>Writes the <c>agent.limit_refused</c> row, then refuses.</summary>
    /// <exception cref="Domain.Common.DomainException">Always: <see cref="AgentErrors.LimitRefused"/>.</exception>
    public async Task RefuseOverLimitAsync(Guid commandKey, int? conversationId, string limit, CancellationToken cancellationToken)
    {
        await RecordAsync(
            AgentAuditEntries.LimitRefused(LedgerKey(commandKey, AgentAuditEntries.LimitRefusedAction), user.UserId, conversationId, limit, time.GetUtcNow()),
            cancellationToken).ConfigureAwait(false);
        throw AgentErrors.LimitRefusedError(limit);
    }

    /// <summary>A key of its own for each thing a command records, the same on every repeat of the command.</summary>
    internal static Guid DerivedKey(Guid commandKey, string purpose)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData([.. commandKey.ToByteArray(), .. Encoding.UTF8.GetBytes(purpose)], hash);
        return new Guid(hash[..16]);
    }

    private static Guid LedgerKey(Guid commandKey, string action) => DerivedKey(commandKey, action);

    private Task RecordAsync(AuditEntry entry, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                var used = await audit.GetByCreationKeyAsync(entry.CreationKey, a => new LedgerKeyUse(a.Action, a.ActorUserId), ct).ConfigureAwait(false);
                if (used is null)
                {
                    audit.Add(entry);
                }
                else if (used.Action != entry.Action || used.ActorUserId != entry.ActorUserId)
                {
                    throw AgentErrors.CreationKeyInUseError();
                }
            },
            cancellationToken);

    [LoggerMessage(EventId = 1, EventName = "AgentSecretBlocked", Level = LogLevel.Warning, Message = "{Code}: the secret scan refused {Where}; nothing of it was stored.")]
    private static partial void LogSecretBlocked(ILogger logger, string code, string where);
}
