using System.Security.Cryptography;
using System.Text;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Conversations;

public enum MessageRole
{
    User = 1,
    Assistant = 2,
    System = 3,
}

public enum MessageOrigin
{
    UserTyped = 1,
    Notice = 2,
    ToolResults = 3,
    ModelResponse = 4,
    SystemNotice = 5,
}

/// <param name="ContentLength">In UTF-16 code units, as <see cref="string.Length"/> counts them.</param>
public sealed record MessageLength(int Sequence, int ContentLength);

/// <summary>
/// Insert-only: no method changes or removes a message, and the runtime role can't either; only retention deletes it, with its
/// whole conversation (docs/23 §6, §11). <see cref="ContentJson"/> is the API's <c>content</c> array exactly as sent or received.
/// </summary>
public sealed class ConversationMessage
{
    public const int ContentMaxLength = 1_048_576;

    public const int ReadMaxCount = 200;

    /// <summary>Characters of content one read returns at most; the largest message still fits a page alone.</summary>
    public const int ReadMaxContentLength = ContentMaxLength;

    private ConversationMessage()
    {
    }

    public int Id { get; private set; }

    public Guid CreationKey { get; private set; }

    public int ConversationId { get; private set; }

    public int Sequence { get; private set; }

    public MessageRole Role { get; private set; }

    public MessageOrigin Origin { get; private set; }

    public string ContentJson { get; private set; } = string.Empty;

    public byte[] ContentSha256 { get; private set; } = [];

    /// <summary>Fixed at insert: a request built later never contained a row excluded here, so excluding it is not an edit (docs/23 §6.1).</summary>
    public bool InContext { get; private set; }

    /// <summary>For a <see cref="MessageOrigin.ToolResults"/> row, the assistant message it answers: unique, so it is appended once (docs/23 §4.1).</summary>
    public int? ForAssistantSequence { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    /// <summary>The user-role message that answers every <c>tool_use</c> of the assistant message at <paramref name="forAssistantSequence"/>.</summary>
    public static ConversationMessage ToolResults(Guid creationKey, int conversationId, int sequence, int forAssistantSequence, string contentJson, DateTimeOffset nowUtc)
    {
        if (forAssistantSequence < 1 || forAssistantSequence >= sequence)
        {
            throw new DomainException(ConversationErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "Tool results answer an earlier assistant message.");
        }

        var message = Record(creationKey, conversationId, sequence, MessageRole.User, MessageOrigin.ToolResults, contentJson, inContext: true, nowUtc);
        message.ForAssistantSequence = forAssistantSequence;
        return message;
    }

    public static ConversationMessage Record(
        Guid creationKey, int conversationId, int sequence, MessageRole role, MessageOrigin origin, string contentJson, bool inContext, DateTimeOffset nowUtc)
    {
        if (creationKey == Guid.Empty || conversationId < 1 || sequence < 1 || !Enum.IsDefined(role) || !Enum.IsDefined(origin)
            || string.IsNullOrEmpty(contentJson) || contentJson.Length > ContentMaxLength)
        {
            throw new DomainException(ConversationErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A message needs its key, its conversation, a sequence and its content.");
        }

        return new ConversationMessage
        {
            CreationKey = creationKey,
            ConversationId = conversationId,
            Sequence = sequence,
            Role = role,
            Origin = origin,
            ContentJson = contentJson,
            ContentSha256 = SHA256.HashData(Encoding.UTF8.GetBytes(contentJson)),
            InContext = inContext,
            CreatedAtUtc = nowUtc.ToUniversalTime(),
        };
    }
}
