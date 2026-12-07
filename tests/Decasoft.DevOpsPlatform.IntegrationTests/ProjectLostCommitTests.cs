using Decasoft.DevOpsPlatform.Application.Projects;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

public sealed partial class ProjectPersistenceTests
{
    private static readonly Guid LostCommitMember = Guid.Parse("11111111-0000-0000-0000-000000000004");

    [TestMethod]
    public async Task AMemberAddedWhoseCommitAnswerWasLostIsAddedAndAuditedOnce()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));

        _commits.LoseNextAnswer();
        var memberId = await AdminAsync((s, ct) => s.AddMemberAsync(new AddMemberCommand(Guid.NewGuid(), projectId, 0, LostCommitMember), ct));

        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual(1, await CountAsync<ProjectMember>());
        Assert.AreEqual($"{AuditEntry.ProjectCreated};{AuditEntry.MemberAdded}|{memberId}", Describe(await LedgerAsync()));
    }

    [TestMethod]
    public async Task AMemberRemovedWhoseCommitAnswerWasLostIsRemovedAndAuditedOnce()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        var memberId = await AdminAsync((s, ct) => s.AddMemberAsync(new AddMemberCommand(Guid.NewGuid(), projectId, 0, LostCommitMember), ct));

        _commits.LoseNextAnswer();
        await AdminAsync((s, ct) => s.RemoveMemberAsync(new RemoveMemberCommand(Guid.NewGuid(), memberId, 0), ct));

        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual(0, await CountAsync<ProjectMember>());
        Assert.AreEqual($"{AuditEntry.ProjectCreated};{AuditEntry.MemberAdded}|{memberId};{AuditEntry.MemberRemoved}|{memberId}", Describe(await LedgerAsync()));
    }

    [TestMethod]
    public async Task AKeyTheLedgerHoldsForARenameDoesNotCountAsTheProjectsDeletion()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        var key = Guid.NewGuid();
        await AdminAsync((s, ct) => s.RenameProjectAsync(new RenameProjectCommand(key, projectId, 0, "Payments team"), ct));

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => AdminAsync((s, ct) => s.DeleteProjectAsync(new DeleteProjectCommand(key, projectId, 1), ct)));

        Assert.AreEqual(ProjectErrorCodes.CreationKeyInUse, refused.Code);
        Assert.AreEqual(1, await CountAsync<Project>());
        Assert.AreEqual($"{AuditEntry.ProjectCreated};{AuditEntry.ProjectRenamed}|{projectId}", Describe(await LedgerAsync()));
    }

    [TestMethod]
    public async Task AnotherAdminRepeatingACommandWithItsKeyIsRefused()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        var rename = new RenameProjectCommand(Guid.NewGuid(), projectId, 0, "Payments team");
        await AdminAsync((s, ct) => s.RenameProjectAsync(rename, ct));
        var otherAdminId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [], TestContext.CancellationToken));

        await using var scope = _services!.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ScopeUser>().SignIn(otherAdminId, AppRoles.Admin, Guid.NewGuid());
        var refused = await Assert.ThrowsExactlyAsync<DomainException>(
            () => scope.ServiceProvider.GetRequiredService<ProjectAdministration>().RenameProjectAsync(rename, TestContext.CancellationToken));

        Assert.AreEqual(ProjectErrorCodes.CreationKeyInUse, refused.Code);
        Assert.AreEqual($"{AuditEntry.ProjectCreated};{AuditEntry.ProjectRenamed}|{projectId}", Describe(await LedgerAsync()));
    }

    private static string Describe(List<AuditEntry> ledger) =>
        string.Join(';', ledger.Select(a => a.Action == AuditEntry.ProjectCreated ? a.Action : $"{a.Action}|{a.SubjectId}"));
}
