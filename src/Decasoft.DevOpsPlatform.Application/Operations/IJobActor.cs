namespace Decasoft.DevOpsPlatform.Application.Operations;

/// <summary>
/// A background job's scope acting for the person who started the work it finishes, so the rows it changes and its audit entry
/// name them (docs/17 "Dependency injection"). Sets only who is recorded: the scope gets no roles, so nothing can be authorized
/// as them, and the job records a fact read from Azure and grants nothing.
/// </summary>
public interface IJobActor
{
    /// <exception cref="InvalidOperationException">The scope already acts for someone else, or has a signed-in user.</exception>
    void ActAs(int userId);
}
