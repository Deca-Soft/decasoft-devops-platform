using Bunit;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.ComponentTests;

// DOP-165: Create v2 with the assistant on the request page (docs/23 §13).
public sealed partial class RequestPagesTests
{
    private const string CreateV2 = $"[data-testid={TestIds.RequestCreateV2}]";

    [TestMethod]
    public void TheRequesterCreatesV2WithTheAssistantAndLandsOnItsConversation()
    {
        var conversation = Guid.NewGuid();
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Approved));
        Runner.Answer<ChatDraftViews, Guid>(conversation);
        using var context = CreateContext();
        Runner.Answer<AgentChatOffers, ChatOffer>(ChatOffer.Available);
        var page = RenderDetail(context);

        page.WaitForElement(CreateV2).Click();
        WaitForTheDispatcher(page);

        var start = Assert.ContainsSingle(Runner.CallsTo<ChatDraftViews, Guid>());
        Assert.AreEqual(RequestId, start.Captured.OfType<StartDraftForRequestCommand>().Single().ChangeRequestId);
        Assert.EndsWith($"/requests/new?conversation={conversation}", context.Services.GetRequiredService<NavigationManager>().Uri);
    }

    [TestMethod]
    [DataRow(true, ChangeRequestStatus.Cancelled, ChatOffer.Available)]
    [DataRow(false, ChangeRequestStatus.Submitted, ChatOffer.Available)]
    [DataRow(true, ChangeRequestStatus.Submitted, ChatOffer.Unavailable)]
    public void CreateV2IsOfferedOnlyToTheRequesterOfARequestThatTakesAVersionWhileTheChatIsOffered(bool mine, ChangeRequestStatus status, ChatOffer offer)
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: mine, status: status));
        using var context = CreateContext();
        Runner.Answer<AgentChatOffers, ChatOffer>(offer);

        var page = RenderDetail(context);

        Assert.IsEmpty(page.FindAll(CreateV2));
    }
}
