namespace Decasoft.DevOpsPlatform.Domain.Abstractions;

/// <summary>
/// The signed-in person for the current operation. Lives in Domain because Persistence,
/// which references Domain only, needs it to stamp audit columns.
/// </summary>
public interface ICurrentUser
{
    /// <summary>Platform user id (int key of the Users table).</summary>
    int UserId { get; }

    /// <summary>Microsoft Entra object ID (the token's <c>oid</c> claim).</summary>
    Guid ObjectId { get; }

    /// <summary>
    /// App roles from the sign-in token, fixed until the session ends: a role removed in Entra stays here until then;
    /// nothing re-reads them. Write actions ask Entra ID itself first (IActionGuard in Application).
    /// </summary>
    IReadOnlyList<string> Roles { get; }

    /// <summary>
    /// When the sign-in session the operation acts in was issued; null outside one. An agent turn keeps it, so its ticket is
    /// refused once the person's sessions were ended after it (docs/23 §3).
    /// </summary>
    DateTimeOffset? SessionIssuedAtUtc => null;
}
