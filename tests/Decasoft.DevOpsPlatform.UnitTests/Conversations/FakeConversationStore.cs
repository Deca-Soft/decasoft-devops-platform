using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.UnitTests.Conversations;

/// <summary>
/// Conversations as the SQL repository keeps them: owner-filtered reads, id order, and a retention delete per call. Its unit
/// of work keeps what an operation added only when the operation ends without an error, as the transaction does.
/// </summary>
internal sealed class FakeConversationStore : IConversationRepository, IUnitOfWork, IAuditEntryRepository
{
    private readonly List<(int Id, Conversation Conversation)> _conversations = [];
    private readonly List<(int ConversationId, ConversationMessage Message)> _messages = [];
    private readonly HashSet<int> _deleted = [];
    private readonly List<object> _pending = [];

    public List<AgentTurn> Turns { get; } = [];

    public List<AuditEntry> Ledger { get; } = [];

    /// <summary>Prompt versions that read as retired.</summary>
    public HashSet<string> RetiredPromptVersions { get; } = new(StringComparer.Ordinal);

    public IEnumerable<ConversationMessage> Messages => _messages.Select(m => m.Message);

    public int ConversationCount => _conversations.Count;

    public IEnumerable<Conversation> Conversations => _conversations.Select(c => c.Conversation);

    public int IdOf(Conversation conversation) => _conversations.Single(c => ReferenceEquals(c.Conversation, conversation)).Id;

    public List<int> Deleted { get; } = [];

    /// <summary>Ids the retention procedure finds no longer eligible when it holds the row.</summary>
    public HashSet<int> NoLongerEligible { get; } = [];

    public Action<int>? AfterDelete { get; set; }

    /// <summary>What the procedure throws for a conversation, as SQL Server refusing its delete.</summary>
    public Dictionary<int, Func<Exception>> DeleteFailures { get; } = [];

    public int Add(Conversation conversation)
    {
        var id = _conversations.Count + 1;
        _conversations.Add((id, conversation));
        return id;
    }

    public void AddMessage(int conversationId, ConversationMessage message) => _messages.Add((conversationId, message));

    public Task<TResult?> GetOwnedAsync<TResult>(Guid publicId, int ownerUserId, Expression<Func<Conversation, TResult>> selector, CancellationToken cancellationToken)
    {
        var found = _conversations.Where(c => c.Conversation.PublicId == publicId && c.Conversation.OwnerUserId == ownerUserId).ToList();
        return Task.FromResult(found.Count == 0 ? default : selector.Compile()(WithId(found[0])));
    }

    public Task<IReadOnlyList<MessageLength>> ListOwnedMessageLengthsAsync(int conversationId, int ownerUserId, int afterSequence, int maxCount, CancellationToken cancellationToken)
    {
        IReadOnlyList<MessageLength> rows = [.. OwnedMessages(conversationId, ownerUserId, afterSequence, int.MaxValue, maxCount).Select(m => new MessageLength(m.Sequence, m.ContentJson.Length))];
        return Task.FromResult(rows);
    }

    public Task<IReadOnlyList<TResult>> ListOwnedMessagesAsync<TResult>(
        int conversationId, int ownerUserId, int afterSequence, int throughSequence, int maxCount, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken)
    {
        IReadOnlyList<TResult> rows = [.. OwnedMessages(conversationId, ownerUserId, afterSequence, throughSequence, maxCount).Select(selector.Compile())];
        return Task.FromResult(rows);
    }

    public Task<IReadOnlyList<int>> ListRetentionCandidatesAsync(int afterConversationId, DateTimeOffset lastActivityBeforeUtc, int maxCount, CancellationToken cancellationToken)
    {
        IReadOnlyList<int> ids = [.. _conversations
            .Where(c => c.Id > afterConversationId && c.Conversation.LastActivityUtc < lastActivityBeforeUtc && !_deleted.Contains(c.Id))
            .OrderBy(c => c.Id)
            .Take(maxCount)
            .Select(c => c.Id)];
        return Task.FromResult(ids);
    }

    public Task<int> DeleteExpiredAsync(int conversationId, int retentionDays, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        if (retentionDays < Conversation.MinimumRetentionDays)
        {
            throw new InvalidOperationException("The procedure refuses a retention under 90 days.");
        }

        if (DeleteFailures.TryGetValue(conversationId, out var failure))
        {
            throw failure();
        }

        var deleted = 0;
        if (!NoLongerEligible.Contains(conversationId) && !_deleted.Contains(conversationId)
            && _conversations.Any(c => c.Id == conversationId && c.Conversation.LastActivityUtc < nowUtc.AddDays(-retentionDays)))
        {
            Deleted.Add(conversationId);
            _deleted.Add(conversationId);
            deleted = 1;
        }

        AfterDelete?.Invoke(conversationId);
        return Task.FromResult(deleted);
    }

    private IEnumerable<ConversationMessage> OwnedMessages(int conversationId, int ownerUserId, int afterSequence, int throughSequence, int maxCount) =>
        _conversations.Any(c => c.Id == conversationId && c.Conversation.OwnerUserId == ownerUserId)
            ? _messages.Where(m => m.ConversationId == conversationId && m.Message.Sequence > afterSequence && m.Message.Sequence <= throughSequence)
                .Select(m => m.Message).OrderBy(m => m.Sequence).Take(maxCount)
            : [];

    void IConversationRepository.Add(Conversation conversation) => _pending.Add(conversation);

    public void AddMessage(ConversationMessage message) => _pending.Add(message);

    public void AddTurn(AgentTurn turn) => _pending.Add(turn);

    public Task<ConversationForSend?> GetOwnedForSendAsync(Guid publicId, int ownerUserId, CancellationToken cancellationToken)
    {
        var found = _conversations.Where(c => c.Conversation.PublicId == publicId && c.Conversation.OwnerUserId == ownerUserId).ToList();
        if (found.Count == 0)
        {
            return Task.FromResult<ConversationForSend?>(null);
        }

        var id = found[0].Id;
        var messages = _messages.Where(m => m.ConversationId == id).Select(m => m.Message).ToList();
        return Task.FromResult<ConversationForSend?>(new ConversationForSend(
            WithId(found[0]),
            messages.Count(m => m.Origin == MessageOrigin.UserTyped),
            messages.Count == 0 ? 0 : messages.Max(m => m.Sequence),
            Turns.Any(t => t.ConversationId == id && t.Status is AgentTurnStatus.Queued or AgentTurnStatus.Running)));
    }

    public Task<SendKeyUse?> FindSendAsync(Guid messageKey, Guid turnKey, CancellationToken cancellationToken)
    {
        var message = _messages.FirstOrDefault(m => m.Message.CreationKey == messageKey);
        if (message.Message is null)
        {
            return Task.FromResult<SendKeyUse?>(null);
        }

        var conversation = _conversations.Single(c => c.Id == message.ConversationId).Conversation;
        var turn = Turns.FirstOrDefault(t => t.CreationKey == turnKey && t.ConversationId == message.ConversationId);
        return Task.FromResult<SendKeyUse?>(new SendKeyUse(conversation.PublicId, conversation.OwnerUserId, message.Message.Origin, turn?.Id));
    }

    public Task<TResult?> GetLatestTurnAsync<TResult>(int conversationId, Expression<Func<AgentTurn, TResult>> selector, CancellationToken cancellationToken)
    {
        var latest = Turns.Where(t => t.ConversationId == conversationId).OrderByDescending(t => t.Id).FirstOrDefault();
        return Task.FromResult(latest is null ? default : selector.Compile()(latest));
    }

    public Task<bool> HasActiveTurnAsync(Guid publicId, CancellationToken cancellationToken)
    {
        var ids = _conversations.Where(c => c.Conversation.PublicId == publicId).Select(c => c.Id).ToHashSet();
        return Task.FromResult(Turns.Any(t => ids.Contains(t.ConversationId) && t.Status is AgentTurnStatus.Queued or AgentTurnStatus.Running));
    }

    public Task<bool> IsPromptVersionRetiredAsync(string promptVersion, DateTimeOffset idleSinceUtc, CancellationToken cancellationToken) =>
        Task.FromResult(RetiredPromptVersions.Contains(promptVersion));

    public Task<TResult?> GetOwnedByIdAsync<TResult>(int conversationId, int ownerUserId, Expression<Func<Conversation, TResult>> selector, CancellationToken cancellationToken)
    {
        var found = _conversations.Where(c => c.Id == conversationId && c.Conversation.OwnerUserId == ownerUserId).ToList();
        return Task.FromResult(found.Count == 0 ? default : selector.Compile()(WithId(found[0])));
    }

    public Task<IReadOnlyList<TResult>> ListBoundToRequestAsync<TResult>(int changeRequestId, Expression<Func<Conversation, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<Guid?> FindOpenForRequestAsync(int ownerUserId, int changeRequestId, CancellationToken cancellationToken) =>
        Task.FromResult(_conversations
            .Where(c => c.Conversation.OwnerUserId == ownerUserId && c.Conversation.DraftChangeRequestId == changeRequestId && c.Conversation.Status == ConversationStatus.Open)
            .OrderByDescending(c => c.Id)
            .Select(c => (Guid?)c.Conversation.PublicId)
            .FirstOrDefault());

    public Task<Conversation?> GetForUpdateAsync(int conversationId, CancellationToken cancellationToken) =>
        Task.FromResult(_conversations.Where(c => c.Id == conversationId).Select(WithId).FirstOrDefault());

    public Task<int> RequestStopAsync(int turnId, int conversationId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Stop is a single SQL statement; the SQL tests cover it.");

    public Task SaveAsync(CancellationToken cancellationToken)
    {
        foreach (var row in _pending)
        {
            switch (row)
            {
                case Conversation conversation:
                    _conversations.Add((_conversations.Count + 1, conversation));
                    SetId(conversation, _conversations.Count);
                    break;
                case ConversationMessage message:
                    if (_messages.Any(m => m.Message.CreationKey == message.CreationKey || (m.ConversationId == message.ConversationId && m.Message.Sequence == message.Sequence)))
                    {
                        _pending.Clear();
                        throw new DomainException(PersistenceErrorCodes.DuplicateKey, DomainErrorKind.Conflict, "The row already exists.");
                    }

                    _messages.Add((message.ConversationId, message));
                    break;
                case AgentTurn turn:
                    Turns.Add(turn);
                    SetId(turn, Turns.Count);
                    break;
                case AuditEntry entry:
                    Ledger.Add(entry);
                    break;
            }
        }

        _pending.Clear();
        return Task.CompletedTask;
    }

    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        _pending.Clear();
        try
        {
            await operation(cancellationToken);
            await SaveAsync(cancellationToken);
        }
        finally
        {
            _pending.Clear();
        }
    }

    void IAuditEntryRepository.Add(AuditEntry entry) => _pending.Add(entry);

    public Task<bool> ExistsAsync(Guid creationKey, CancellationToken cancellationToken) => Task.FromResult(Ledger.Any(e => e.CreationKey == creationKey));

    public Task<TResult?> GetByCreationKeyAsync<TResult>(Guid creationKey, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken)
    {
        var entry = Ledger.FirstOrDefault(e => e.CreationKey == creationKey);
        return Task.FromResult(entry is null ? default : selector.Compile()(entry));
    }

    public Task<IReadOnlyList<TResult>> ListLatestForChangeRequestAsync<TResult>(int changeRequestId, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TResult>> ListRequestEntriesAmongAsync<TResult>(IReadOnlyCollection<int> auditEntryIds, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    private static void SetId(object row, int id) => row.GetType().GetProperty("Id")!.SetValue(row, id);

    // The fake has no SQL to give the conversation its id, so the selector reads it from the list instead.
    private static Conversation WithId((int Id, Conversation Conversation) row)
    {
        typeof(Conversation).GetProperty(nameof(Conversation.Id))!.SetValue(row.Conversation, row.Id);
        return row.Conversation;
    }
}
