using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.UnitTests.Security;

namespace Decasoft.DevOpsPlatform.UnitTests.Conversations;

[TestClass]
public sealed class AgentChatOfferTests
{
    [TestMethod]
    [DataRow(AppRoles.Requester)]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.BackupApprover)]
    [DataRow(AppRoles.Admin)]
    public void AChatRoleIsOfferedTheChatWhileItIsOnAndTheInternalApiServesIt(string role) =>
        Assert.AreEqual(ChatOffer.Available, Offer(role, enabled: true, internalApi: true));

    [TestMethod]
    public void AViewerIsNeverOfferedTheChat() =>
        Assert.AreEqual(ChatOffer.NotOffered, Offer(AppRoles.Viewer, enabled: true, internalApi: true));

    [TestMethod]
    [DataRow(false, true, DisplayName = "Agent:Enabled false")]
    [DataRow(true, false, DisplayName = "No Internal Agent API on this host")]
    public void TheChatIsUnavailableWhileItIsOffOrNoAgentsHostCanReachIt(bool enabled, bool internalApi) =>
        Assert.AreEqual(ChatOffer.Unavailable, Offer(AppRoles.Requester, enabled, internalApi));

    private static ChatOffer Offer(string role, bool enabled, bool internalApi)
    {
        var user = new FakeCurrentUser(role);
        return new AgentChatOffers(new RoleAuthorizer(user), new AgentLimits { Enabled = enabled }, new AgentChatAvailability(internalApi)).Get();
    }
}
