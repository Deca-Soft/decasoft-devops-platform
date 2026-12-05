using Decasoft.DevOpsPlatform.Domain.Abstractions;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

/// <summary>
/// Placeholder until signed-in Entra users are mapped to platform users. Fails closed: reading the user
/// throws, so nothing can be saved on behalf of nobody.
/// </summary>
internal sealed class NotSignedInUser : ICurrentUser
{
    public int UserId => throw new InvalidOperationException("No platform user: signed-in users are not mapped to platform users yet.");
}
