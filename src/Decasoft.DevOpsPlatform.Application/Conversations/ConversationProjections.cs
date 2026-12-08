using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

internal sealed record ConversationHeader(int ConversationId, Guid PublicId, ConversationStatus Status, int? DraftChangeRequestId, DateTimeOffset LastActivityUtc, int Version);

internal static class ConversationProjections
{
    public static readonly Expression<Func<Conversation, ConversationHeader>> Header = c =>
        new ConversationHeader(c.Id, c.PublicId, c.Status, c.DraftChangeRequestId, c.LastActivityUtc, c.Version);

    public static readonly Expression<Func<ConversationMessage, ConversationMessageDto>> Message = m =>
        new ConversationMessageDto(m.Sequence, m.Role, m.Origin, m.ContentJson, m.InContext, m.CreatedAtUtc);
}
