using System.Security.Cryptography;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Microsoft.AspNetCore.DataProtection;

namespace Decasoft.DevOpsPlatform.Hosts.Web.InternalAgent;

/// <summary>
/// Layer 2 of the Internal Agent API (docs/23 §3): the user ticket, protected for this host alone, which mints it at claim and
/// verifies it on every later call, until the turn's deadline.
/// </summary>
internal sealed class AgentTickets(IDataProtectionProvider dataProtection)
{
    public const string Purpose = "DevOpsPlatform.AgentTicket.v1";

    private readonly ITimeLimitedDataProtector _protector = dataProtection.CreateProtector(Purpose).ToTimeLimitedDataProtector();

    public string Protect(AgentTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        return _protector.Protect(JsonSerializer.Serialize(ticket), ticket.ExpiresAtUtc);
    }

    /// <returns>Null for a ticket that is missing, tampered with, protected for another purpose or past its expiry.</returns>
    public AgentTicket? Unprotect(string? protectedTicket)
    {
        if (string.IsNullOrEmpty(protectedTicket))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<AgentTicket>(_protector.Unprotect(protectedTicket));
        }
        catch (Exception error) when (error is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }
}

/// <summary>The scope's user on an Internal Agent API call, once its ticket passed every check: the person who sent the turn.</summary>
internal sealed class TicketUser(AgentTicket ticket) : ICurrentUser
{
    public int UserId => ticket.UserId;

    public Guid ObjectId => ticket.ObjectId;

    /// <summary>The roles the Send acted with, as the guard found them in Entra ID then.</summary>
    public IReadOnlyList<string> Roles { get; } = [.. AppRoles.All.Where(role => (SignInRoles.From([role]) & ticket.Roles) != 0)];

    public DateTimeOffset? SessionIssuedAtUtc => ticket.SessionIssuedAtUtc;
}
