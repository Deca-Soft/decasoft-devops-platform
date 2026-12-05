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
    /// App roles from the sign-in token, fixed for the session: approval and Admin services re-read them from the
    /// source of truth (docs/17, "Stale user in a circuit").
    /// </summary>
    IReadOnlyList<string> Roles { get; }
}
