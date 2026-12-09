using Bunit;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.ComponentTests;

// DOP-165: Create v2 with the assistant on the request page and in My requests (docs/23 §13).
public sealed partial class RequestPagesTests
{
    private const string CreateV2 = $"[data-testid={TestIds.RequestCreateV2}]";

    [TestMethod]
    public void TheRequesterCreatesV2WithTheAssistantAndLandsOnItsConversation()
    {
        var conversation = Guid.NewGuid();
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Approved, origin: ChangeRequestOrigin.Assistant));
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
    [DataRow(true, ChangeRequestStatus.Cancelled, ChatOffer.Available, ChangeRequestOrigin.Assistant)]
    [DataRow(false, ChangeRequestStatus.Submitted, ChatOffer.Available, ChangeRequestOrigin.Assistant)]
    [DataRow(true, ChangeRequestStatus.Submitted, ChatOffer.Unavailable, ChangeRequestOrigin.Assistant)]
    [DataRow(true, ChangeRequestStatus.Submitted, ChatOffer.Available, ChangeRequestOrigin.Form)]
    public void CreateV2IsOfferedOnlyToTheRequesterOfAnAssistantRequestThatTakesAVersionWhileTheChatIsOffered(bool mine, ChangeRequestStatus status, ChatOffer offer, ChangeRequestOrigin origin)
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: mine, status: status, origin: origin));
        using var context = CreateContext();
        Runner.Answer<AgentChatOffers, ChatOffer>(offer);

        var page = RenderDetail(context);

        Assert.IsEmpty(page.FindAll(CreateV2));
    }

    [TestMethod]
    public void MyRequestsOffersCreateV2OnEachRequestThatTakesAVersionAndOpensItsConversation()
    {
        var conversation = Guid.NewGuid();
        var approved = Page(isMine: true, status: ChangeRequestStatus.Approved, origin: ChangeRequestOrigin.Assistant).Request.Summary;
        var cancelled = Page(isMine: true, status: ChangeRequestStatus.Cancelled, origin: ChangeRequestOrigin.Assistant).Request.Summary with { ChangeRequestId = RequestId + 1 };
        var form = Page(isMine: true, status: ChangeRequestStatus.Approved).Request.Summary with { ChangeRequestId = RequestId + 2 };
        Runner.Answer<ChangeRequestDrafts, ChangeRequestListDto>(new ChangeRequestListDto(Requester, [approved, cancelled, form], MoreThanListed: false));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names(production: false));
        Runner.Answer<ChatDraftViews, Guid>(conversation);
        using var context = CreateContext();
        Runner.Answer<AgentChatOffers, ChatOffer>(ChatOffer.Available);
        var page = context.Render<MyRequests>();

        var buttons = page.WaitForElements(CreateV2);
        Assert.AreEqual($"{RequestId}", string.Join('|', buttons.Select(b => b.GetAttribute("data-request"))));
        buttons[0].Click();
        WaitForTheDispatcher(page);

        var start = Assert.ContainsSingle(Runner.CallsTo<ChatDraftViews, Guid>());
        Assert.AreEqual(RequestId, start.Captured.OfType<StartDraftForRequestCommand>().Single().ChangeRequestId);
        Assert.EndsWith($"/requests/new?conversation={conversation}", context.Services.GetRequiredService<NavigationManager>().Uri);
    }

    [TestMethod]
    public void MyRequestsOffersNoCreateV2WhileTheChatIsNotOffered()
    {
        Runner.Answer<ChangeRequestDrafts, ChangeRequestListDto>(new ChangeRequestListDto(Requester, [Page(isMine: true, status: ChangeRequestStatus.Approved, origin: ChangeRequestOrigin.Assistant).Request.Summary], MoreThanListed: false));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names(production: false));
        using var context = CreateContext();

        var page = context.Render<MyRequests>();

        page.WaitForElement($"[data-testid={TestIds.RequestListItem}]");
        Assert.IsEmpty(page.FindAll(CreateV2));
    }

    [TestMethod]
    public void ACreateV2TheServerRefusesInMyRequestsSaysWhyAndStaysOnTheList()
    {
        Runner.Answer<ChangeRequestDrafts, ChangeRequestListDto>(new ChangeRequestListDto(Requester, [Page(isMine: true, status: ChangeRequestStatus.Approved, origin: ChangeRequestOrigin.Assistant).Request.Summary], MoreThanListed: false));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names(production: false));
        Runner.Fail<ChatDraftViews, Guid>(new DomainException(ChangeRequestErrorCodes.NotFound, DomainErrorKind.NotFound, "Not found."));
        using var context = CreateContext();
        Runner.Answer<AgentChatOffers, ChatOffer>(ChatOffer.Available);
        var page = context.Render<MyRequests>();

        page.WaitForElement(CreateV2).Click();

        page.WaitForElement($"[data-testid={TestIds.MyRequestsError}]");
        Assert.EndsWith("/", context.Services.GetRequiredService<NavigationManager>().Uri);
    }
}
