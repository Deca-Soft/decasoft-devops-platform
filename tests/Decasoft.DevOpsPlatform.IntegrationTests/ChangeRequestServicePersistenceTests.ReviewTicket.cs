using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

public sealed partial class ChangeRequestServicePersistenceTests
{
    [TestMethod]
    public async Task AReviewStepsTicketCarriesWhoeverStartedItsChainNotTheConversationsOwner()
    {
        var chain = await ChainAtStep0Async("sttkt01");
        await InScopeAsync<PlatformDbContext>(db => db.Set<ReviewChain>().Where(c => c.Id == chain.ChainId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.StartedByUserId, _approverId), TestContext.CancellationToken));
        var approver = await InScopeAsync<PlatformDbContext, Guid>(db => db.Set<User>().Where(u => u.Id == _approverId).Select(u => u.ObjectId).SingleAsync(TestContext.CancellationToken));

        var claimed = await ClaimReviewAsync(Guid.NewGuid(), new ReviewerPrompt("Requester1", Reviewer1Version, 2048));

        Assert.AreEqual($"{_approverId}|{approver}|{chain.ConversationId}", $"{claimed!.Ticket.UserId}|{claimed.Ticket.ObjectId}|{claimed.Ticket.ConversationId}");
        Assert.AreEqual(_requesterId, await InScopeAsync<IReviewRepository, int?>(t => t.FindReviewRequesterAsync(claimed.Turn.TurnId, TestContext.CancellationToken)), "The step is attributed to the requester; it reserves on no User counter.");
    }
}
