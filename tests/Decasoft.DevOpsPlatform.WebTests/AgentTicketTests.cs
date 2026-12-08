using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.Hosts.Web.InternalAgent;
using Microsoft.AspNetCore.DataProtection;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed class AgentTicketTests
{
    private static readonly AgentTicket Ticket = new(
        UserId: 7,
        ObjectId: Guid.Parse("0f1e2d3c-4b5a-4968-8776-a5b4c3d2e1f0"),
        Roles: UserRoles.Requester | UserRoles.Approver,
        ConversationId: 3,
        TurnId: 11,
        LeaseOwner: Guid.Parse("4b1c2d3e-0000-4000-8000-000000000001"),
        SessionIssuedAtUtc: new DateTimeOffset(2026, 12, 8, 8, 0, 0, TimeSpan.Zero),
        ExpiresAtUtc: DateTimeOffset.UtcNow.AddMinutes(5));

    [TestMethod]
    public void ATicketProtectedAndUnprotectedRoundTripsItsPayload()
    {
        var tickets = new AgentTickets(new EphemeralDataProtectionProvider());

        var read = tickets.Unprotect(tickets.Protect(Ticket));

        Assert.AreEqual(Ticket, read);
    }

    [TestMethod]
    public void ATicketPastItsExpiryIsRefused()
    {
        var tickets = new AgentTickets(new EphemeralDataProtectionProvider());

        var read = tickets.Unprotect(tickets.Protect(Ticket with { ExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(-1) }));

        Assert.IsNull(read);
    }

    [TestMethod]
    public void ATamperedTicketIsRefused()
    {
        var tickets = new AgentTickets(new EphemeralDataProtectionProvider());
        var protectedTicket = tickets.Protect(Ticket).ToCharArray();
        var middle = protectedTicket.Length / 2;
        protectedTicket[middle] = protectedTicket[middle] == 'A' ? 'B' : 'A';

        var read = tickets.Unprotect(new string(protectedTicket));

        Assert.IsNull(read);
    }

    [TestMethod]
    public void ATicketOfAnotherKeyRingOrPurposeIsRefused()
    {
        var provider = new EphemeralDataProtectionProvider();
        var otherPurpose = provider.CreateProtector("DevOpsPlatform.Other").ToTimeLimitedDataProtector().Protect("{}", DateTimeOffset.UtcNow.AddMinutes(5));

        Assert.IsNull(new AgentTickets(provider).Unprotect(otherPurpose));
        Assert.IsNull(new AgentTickets(provider).Unprotect(new AgentTickets(new EphemeralDataProtectionProvider()).Protect(Ticket)));
        Assert.IsNull(new AgentTickets(provider).Unprotect(""));
    }

    [TestMethod]
    public void TheTicketUserIsThePersonWithTheRolesTheSendActedWith()
    {
        var user = new TicketUser(Ticket);

        string[] roles = [AppRoles.Requester, AppRoles.Approver];
        Assert.AreEqual($"7|{Ticket.ObjectId}|{string.Join(',', roles.Order(StringComparer.Ordinal))}|{Ticket.SessionIssuedAtUtc:O}", $"{user.UserId}|{user.ObjectId}|{string.Join(',', user.Roles.Order(StringComparer.Ordinal))}|{user.SessionIssuedAtUtc:O}");
    }
}
