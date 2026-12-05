using Decasoft.DevOpsPlatform.Domain.Abstractions;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

/// <summary>
/// Placeholder until Microsoft Entra sign-in is wired. Fails closed: reading the user throws,
/// so nothing can be saved on behalf of nobody.
/// </summary>
internal sealed class NotSignedInUser : ICurrentUser
{
    public int UserId => throw new InvalidOperationException("No signed-in user: Entra sign-in is not configured yet.");
}
