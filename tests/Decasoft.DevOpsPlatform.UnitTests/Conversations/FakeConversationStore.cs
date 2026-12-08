using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.UnitTests.Conversations;

/// <summary>Conversations as the SQL repository keeps them: owner-filtered reads, id order, and a retention delete per call.</summary>
internal sealed class FakeConversationStore : IConversationRepository
{
    private readonly List<(int Id, Conversation Conversation)> _conversations = [];
    private readonly List<(int ConversationId, ConversationMessage Message)> _messages = [];
    private readonly HashSet<int> _deleted = [];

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

    // The fake has no SQL to give the conversation its id, so the selector reads it from the list instead.
    private static Conversation WithId((int Id, Conversation Conversation) row)
    {
        typeof(Conversation).GetProperty(nameof(Conversation.Id))!.SetValue(row.Conversation, row.Id);
        return row.Conversation;
    }
}
