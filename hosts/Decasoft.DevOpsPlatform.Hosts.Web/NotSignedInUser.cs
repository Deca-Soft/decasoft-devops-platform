using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

/// <summary>
/// The user of every scope the circuit runner did not open: HTTP requests (sign-in included) and background jobs.
/// Fails closed: reading the user throws, so nothing can be saved on behalf of nobody.
/// </summary>
internal sealed class NotSignedInUser : ICurrentUser
{
    public int UserId => throw NoUser();

    public Guid ObjectId => throw NoUser();

    public IReadOnlyList<string> Roles => throw NoUser();

    private static InvalidOperationException NoUser() =>
        new("No signed-in user in this scope: only operations run from a circuit act as a user.");
}

/// <summary>
/// The scope's <see cref="ICurrentUser"/>: nobody until the circuit runner signs its user in, the Internal Agent API the
/// person its verified ticket names, or a background job acts for the person who started its work (<see cref="IJobActor"/>).
/// </summary>
internal sealed class OperationUser : ICurrentUser, IJobActor, IStepUpEvidence
{
    private ICurrentUser _user = new NotSignedInUser();

    public int UserId => _user.UserId;

    public Guid ObjectId => _user.ObjectId;

    public IReadOnlyList<string> Roles => _user.Roles;

    public DateTimeOffset? SessionIssuedAtUtc => _user.SessionIssuedAtUtc;

    // Only a circuit's session can carry one: an agent turn or a job never stands in for a verification.
    public StepUpProof? Proof => (_user as SignedInUser)?.StepUp;

    public void SignIn(SignedInUser user) => Take(user);

    /// <summary>For an Internal Agent API request only, after its ticket passed every check (docs/23 §3).</summary>
    public void SignInForTurn(InternalAgent.TicketUser user) => Take(user);

    public void ActAs(int userId)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(userId, 1);
        if (_user is JobActor { UserId: var actingFor } && actingFor == userId)
        {
            return;
        }

        Take(new JobActor(userId));
    }

    private void Take(ICurrentUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (_user is not NotSignedInUser)
        {
            throw new InvalidOperationException("This scope already has a user.");
        }

        _user = user;
    }

    // Who a job's write is recorded for; no roles and no object ID, so nothing can be authorized as them.
    private sealed class JobActor(int userId) : ICurrentUser
    {
        public int UserId { get; } = userId;

        public Guid ObjectId => throw new InvalidOperationException("A job acting for a person has no object ID.");

        public IReadOnlyList<string> Roles => throw new InvalidOperationException("A job acting for a person has no roles.");
    }
}
