using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.UnitTests.Requests;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Security;

// DOP-43: the guard's step-up check, with the verification's facts as the session would carry them.
[TestClass]
public sealed class StepUpTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 21, 0, 0, TimeSpan.Zero);
    private static readonly string Bundle = new('a', 64);
    private static readonly StepUpSubject ThisApproval = StepUpSubject.Approval(5, Bundle);

    [TestMethod]
    public async Task AVerificationWithASecondFactorForThisApprovalLetsTheApprovalThrough()
    {
        var guard = Guard(Proof(ThisApproval, secondsAgo: 60));

        var roles = await guard.DemandAsync(AppAction.ApproveRequest, ThisApproval, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { AppRoles.Approver }, roles.ToArray());
    }

    [TestMethod]
    [DataRow(300, null)]
    [DataRow(301, AuthErrorCodes.StepUpExpired)]
    [DataRow(-300, null)]
    [DataRow(-301, AuthErrorCodes.StepUpExpired)]
    public async Task AVerificationCountsForFiveMinutesOfItsAuthenticationTime(int secondsAgo, string? refusal)
    {
        var guard = Guard(Proof(ThisApproval, secondsAgo));

        var code = await RefusalAsync(() => guard.DemandAsync(AppAction.ApproveRequest, ThisApproval, CancellationToken.None));

        Assert.AreEqual(refusal, code);
    }

    [TestMethod]
    [DataRow("pwd")]
    [DataRow("pwd,rsa")]
    [DataRow("")]
    public async Task AVerificationWhoseTokenReportsNoSecondFactorIsRefused(string methods)
    {
        var guard = Guard(Proof(ThisApproval, secondsAgo: 10, methods.Split(',', StringSplitOptions.RemoveEmptyEntries)));

        var code = await RefusalAsync(() => guard.DemandAsync(AppAction.ApproveRequest, ThisApproval, CancellationToken.None));

        Assert.AreEqual(AuthErrorCodes.StepUpWithoutMfa, code);
    }

    [TestMethod]
    public async Task ASessionWithNoVerificationIsSentToVerify()
    {
        var guard = Guard(proof: null);

        var code = await RefusalAsync(() => guard.DemandAsync(AppAction.ApproveRequest, ThisApproval, CancellationToken.None));

        Assert.AreEqual(AuthErrorCodes.StepUpRequired, code);
    }

    [TestMethod]
    [DataRow(6, "a", "ApproveRequest", DisplayName = "another request")]
    [DataRow(5, "b", "ApproveRequest", DisplayName = "another bundle of the same request")]
    [DataRow(5, "a", "MarkRequestRun", DisplayName = "another action on the same bundle")]
    public async Task AVerificationIsBoundToItsActionItsRequestAndItsBundle(int changeRequestId, string bundleCharacter, string verifiedFor)
    {
        var proof = Proof(StepUpSubject.Approval(changeRequestId, new string(bundleCharacter[0], 64)), secondsAgo: 10) with { Action = Enum.Parse<AppAction>(verifiedFor) };
        var guard = Guard(proof);

        var code = await RefusalAsync(() => guard.DemandAsync(AppAction.ApproveRequest, ThisApproval, CancellationToken.None));

        Assert.AreEqual(AuthErrorCodes.StepUpRequired, code);
    }

    [TestMethod]
    public async Task AnActionDemandedWithoutAStepUpNeedsNoVerification()
    {
        var guard = Guard(proof: null);

        var roles = await guard.DemandAsync(AppAction.ApproveRequest, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { AppRoles.Approver }, roles.ToArray());
    }

    [TestMethod]
    public async Task TheRolesAreCheckedBeforeTheVerification()
    {
        var guard = Guard(proof: null, new FakeCurrentUser(AppRoles.Requester));

        var code = await RefusalAsync(() => guard.DemandAsync(AppAction.ApproveRequest, ThisApproval, CancellationToken.None));

        Assert.AreEqual(AuthErrorCodes.Forbidden, code);
    }

    [TestMethod]
    public async Task ARefusedVerificationNeverAsksEntraId()
    {
        var directory = new CountingDirectory();
        var guard = Guard(proof: null, directory: directory, settings: new EntraCheckSettings(new EntraApplication(Guid.NewGuid(), Guid.NewGuid())));

        await RefusalAsync(() => guard.DemandAsync(AppAction.ApproveRequest, ThisApproval, CancellationToken.None));

        Assert.AreEqual(0, directory.Calls);
    }

    [TestMethod]
    public async Task EveryStepUpRefusalIsForbiddenWithItsOwnCode()
    {
        var errors = new List<DomainException>();
        foreach (var proof in new[] { null, Proof(ThisApproval, secondsAgo: 301), Proof(ThisApproval, secondsAgo: 1, ["pwd"]) })
        {
            errors.Add(await Assert.ThrowsExactlyAsync<DomainException>(() => Guard(proof).DemandAsync(AppAction.ApproveRequest, ThisApproval, CancellationToken.None)));
        }

        CollectionAssert.AreEqual(
            new[] { AuthErrorCodes.StepUpRequired, AuthErrorCodes.StepUpExpired, AuthErrorCodes.StepUpWithoutMfa },
            errors.Select(error => error.Code).ToArray());
        Assert.IsTrue(errors.All(error => error.Kind == DomainErrorKind.Forbidden));
    }

    [TestMethod]
    [DataRow("request:5:ab", true)]
    [DataRow("", true)]
    [DataRow("request:5:<script>", false)]
    [DataRow("request 5", false)]
    [DataRow(null, false)]
    public void ASubjectIsMadeOnlyOfTextThatTravelsSafelyInAUrlAndACookie(string? text, bool parses) =>
        Assert.AreEqual(parses, StepUpSubject.Parse(text) is not null);

    [TestMethod]
    public void ASubjectLongerThanItsLimitIsNoSubject() =>
        Assert.IsNull(StepUpSubject.Parse(new string('a', StepUpSubject.MaxLength + 1)));

    [TestMethod]
    public void AnApprovalsSubjectNamesItsRequestAndItsBundle() =>
        Assert.AreEqual("request:5:" + Bundle, ThisApproval.Value);

    private static StepUpProof Proof(StepUpSubject subject, int secondsAgo, string[]? methods = null) =>
        new(AppAction.ApproveRequest, subject, Now.AddSeconds(-secondsAgo), methods ?? ["pwd", "mfa"]);

    private static async Task<string?> RefusalAsync(Func<Task> demand)
    {
        try
        {
            await demand();
            return null;
        }
        catch (DomainException error)
        {
            return error.Code;
        }
    }

    private static EntraActionGuard Guard(StepUpProof? proof, FakeCurrentUser? user = null, CountingDirectory? directory = null, EntraCheckSettings? settings = null)
    {
        user ??= new FakeCurrentUser(AppRoles.Approver);
        var time = new FakeTimeProvider(Now);
        return new EntraActionGuard(
            new RoleAuthorizer(user),
            user,
            directory ?? new CountingDirectory(),
            new UserSessions(new NoUsers(), new FakeRequestStore(), new SessionEndNotifier(NullLogger<SessionEndNotifier>.Instance), time),
            settings ?? new EntraCheckSettings(Application: null),
            new StepUpCheck(new FakeStepUpEvidence(proof), time),
            NullLogger<EntraActionGuard>.Instance);
    }

    private sealed class CountingDirectory : IEntraDirectory
    {
        public int Calls { get; private set; }

        public Task<EntraAccount?> FindAccountAsync(Guid objectId, EntraApplication application, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult<EntraAccount?>(new EntraAccount(AccountEnabled: true, [AppRoles.Approver]));
        }
    }
}

/// <summary>The step-up verification a session carries, as the web host reads it from the session.</summary>
internal sealed class FakeStepUpEvidence(StepUpProof? proof) : IStepUpEvidence
{
    public StepUpProof? Proof { get; } = proof;
}
