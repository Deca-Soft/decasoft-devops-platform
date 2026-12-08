using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.UnitTests.Conversations;

/// <summary>Conversations as the SQL repository keeps them: owner-filtered reads, id order, and a retention delete per call.</summary>
internal sealed class FakeConversationStore : IConversationRepository
{
    private readonly List<(int Id, Conversation Conversation)> _conversations = [];
    private readonly List<(int ConversationId, ConversationMessage Message)> _messages = [];

    public List<int> Deleted { get; } = [];

    /// <summary>Ids the retention procedure finds no longer eligible when it holds the row.</summary>
    public HashSet<int> NoLongerEligible { get; } = [];

    public Action<int>? AfterDelete { get; set; }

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

    public Task<IReadOnlyList<TResult>> ListOwnedMessagesAsync<TResult>(
        int conversationId, int ownerUserId, int afterSequence, int maxCount, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken)
    {
        var owned = _conversations.Any(c => c.Id == conversationId && c.Conversation.OwnerUserId == ownerUserId);
        var compiled = selector.Compile();
        IReadOnlyList<TResult> rows = owned
            ? [.. _messages.Where(m => m.ConversationId == conversationId && m.Message.Sequence > afterSequence).OrderBy(m => m.Message.Sequence).Take(maxCount).Select(m => compiled(m.Message))]
            : [];
        return Task.FromResult(rows);
    }

    public Task<IReadOnlyList<int>> ListRetentionCandidatesAsync(int afterConversationId, DateTimeOffset lastActivityBeforeUtc, int maxCount, CancellationToken cancellationToken)
    {
        IReadOnlyList<int> ids = [.. _conversations
            .Where(c => c.Id > afterConversationId && c.Conversation.LastActivityUtc < lastActivityBeforeUtc && !Deleted.Contains(c.Id))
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

        var deleted = 0;
        if (!NoLongerEligible.Contains(conversationId) && !Deleted.Contains(conversationId)
            && _conversations.Any(c => c.Id == conversationId && c.Conversation.LastActivityUtc < nowUtc.AddDays(-retentionDays)))
        {
            Deleted.Add(conversationId);
            deleted = 1;
        }

        AfterDelete?.Invoke(conversationId);
        return Task.FromResult(deleted);
    }

    // The fake has no SQL to give the conversation its id, so the selector reads it from the list instead.
    private static Conversation WithId((int Id, Conversation Conversation) row)
    {
        typeof(Conversation).GetProperty(nameof(Conversation.Id))!.SetValue(row.Conversation, row.Id);
        return row.Conversation;
    }
}
