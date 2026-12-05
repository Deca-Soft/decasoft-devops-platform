namespace Decasoft.DevOpsPlatform.Domain.Abstractions;

/// <summary>
/// The signed-in person for the current operation. Lives in Domain because Persistence,
/// which references Domain only, needs it to stamp audit columns.
/// </summary>
public interface ICurrentUser
{
    /// <summary>Platform user id (int key of the Users table).</summary>
    int UserId { get; }
}
