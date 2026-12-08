using System.Security.Cryptography;
using System.Text;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.UnitTests.Conversations;

[TestClass]
public sealed class ConversationEntityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void AStartedConversationIsOpenWithAPublicIdOfItsOwnAndItsCreationAsItsLastActivity()
    {
        var first = Conversation.Start(Guid.NewGuid(), 7, Now);
        var second = Conversation.Start(Guid.NewGuid(), 7, Now);

        Assert.AreEqual($"{ConversationStatus.Open}|7|{Now}|0", $"{first.Status}|{first.OwnerUserId}|{first.LastActivityUtc}|{first.Version}");
        Assert.AreNotEqual(first.PublicId, second.PublicId);
        Assert.AreNotEqual(Guid.Empty, first.PublicId);
    }

    [TestMethod]
    public void AMessageKeepsTheHashOfItsContentAsStored()
    {
        const string Content = "[{\"type\":\"text\",\"text\":\"¿Qué grupo?\"}]";

        var message = ConversationMessage.Record(Guid.NewGuid(), 3, 1, MessageRole.User, MessageOrigin.UserTyped, Content, inContext: true, Now);

        CollectionAssert.AreEqual(SHA256.HashData(Encoding.UTF8.GetBytes(Content)), message.ContentSha256);
    }

    // The same pattern the ledger's checks hold for the same key: ^[a-zA-Z0-9_-]+$.
    [TestMethod]
    [DataRow("", DisplayName = "Empty")]
    [DataRow("toolu_01.AbCd", DisplayName = "A dot")]
    [DataRow("toolu_01 AbCd", DisplayName = "A space")]
    [DataRow("toolu_01ÄbCd", DisplayName = "A non-ASCII letter")]
    public void AToolUseIdOutsideTheApisCharactersIsRefused(string toolUseId)
    {
        var start = Assert.ThrowsExactly<DomainException>(() => AgentToolCallStart.Record(3, toolUseId, 4, "projects_list_mine_v1", "{}", Now));
        var result = Assert.ThrowsExactly<DomainException>(() => AgentToolCallResult.Record(3, toolUseId, "{}", isError: false, code: null, Now));

        Assert.AreEqual($"{ConversationErrorCodes.ReferenceInvalid}|{ConversationErrorCodes.ReferenceInvalid}", $"{start.Code}|{result.Code}");
    }

    [TestMethod]
    [DataRow(0, DisplayName = "Sequence 0")]
    [DataRow(-1, DisplayName = "A negative sequence")]
    public void AMessageOutsideItsConversationsSequenceIsRefused(int sequence) =>
        Assert.ThrowsExactly<DomainException>(() => ConversationMessage.Record(Guid.NewGuid(), 3, sequence, MessageRole.User, MessageOrigin.UserTyped, "[]", inContext: true, Now));

    [TestMethod]
    [DataRow("0123456789ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef", DisplayName = "Upper-case hex")]
    [DataRow("0123456789abcdef", DisplayName = "Too short")]
    public void APromptVersionThatIsNotALowerCaseSha256IsRefused(string promptVersion) =>
        Assert.ThrowsExactly<DomainException>(() => AgentPromptVersion.Register(promptVersion, "Chat", 2048, null));
}
