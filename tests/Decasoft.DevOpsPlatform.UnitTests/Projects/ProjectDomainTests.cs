using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Projects;

namespace Decasoft.DevOpsPlatform.UnitTests.Projects;

[TestClass]
public sealed class ProjectDomainTests
{
    private static readonly Guid Subscription = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

    [TestMethod]
    [DataRow("p")]
    [DataRow("Payments")]
    [DataRow("-payments")]
    [DataRow("payments-")]
    [DataRow("pay ments")]
    [DataRow("payments-and-billing-for-europe-1")]
    [DataRow("pay‮ments")]
    [DataRow("pay​ments")]
    [DataRow("pay\u0007ments")]
    public void AKeyThatIsNotAShortLowerCaseSlugIsRefused(string key)
    {
        var error = Assert.ThrowsExactly<DomainException>(() => Project.Create(Guid.NewGuid(), key, "Payments"));

        Assert.AreEqual(ProjectErrorCodes.KeyInvalid, error.Code);
    }

    [TestMethod]
    [DataRow("Pay‮ments", DisplayName = "Right-to-left override (Cf)")]
    [DataRow("Pay⁦ments⁩", DisplayName = "Left-to-right isolate (Cf)")]
    [DataRow("Pay​ments", DisplayName = "Zero-width space (Cf)")]
    [DataRow("Pay­ments", DisplayName = "Soft hyphen (Cf)")]
    [DataRow("Pay\u0007ments", DisplayName = "Bell (Cc)")]
    [DataRow("Pay\u0085ments", DisplayName = "Next line (Cc)")]
    [DataRow("Pay\U000E0041ments", DisplayName = "Tag letter, outside the BMP (Cf)")]
    public void ANameWithAControlOrFormatCharacterIsRefused(string name)
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");

        Assert.AreEqual(ProjectErrorCodes.NameInvalid, Assert.ThrowsExactly<DomainException>(() => Project.Create(Guid.NewGuid(), "billing", name)).Code);
        Assert.AreEqual(ProjectErrorCodes.NameInvalid, Assert.ThrowsExactly<DomainException>(() => project.Rename(0, name)).Code);
        Assert.AreEqual(ProjectErrorCodes.EnvironmentNameInvalid,
            Assert.ThrowsExactly<DomainException>(() => project.AddEnvironment(0, Guid.NewGuid(), name, Subscription, "rg-payments")).Code);
        Assert.AreEqual("Payments|0", $"{project.Name}|{project.Version}");
    }

    [TestMethod]
    public void TwoNamesThatDifferOnlyInCaseShareANameKey() =>
        Assert.AreEqual(Project.Create(Guid.NewGuid(), "a1", "Payments EU").NameKey, Project.Create(Guid.NewGuid(), "b1", "PAYMENTS eu").NameKey);

    [TestMethod]
    public void ANewProjectStartsAtVersionZeroWithItsNameTrimmed()
    {
        var project = Project.Create(Guid.NewGuid(), "payments-eu", "  Payments EU  ");

        Assert.AreEqual("payments-eu|Payments EU|0", $"{project.Key}|{project.Name}|{project.Version}");
    }

    [TestMethod]
    public void AddingAnEnvironmentOrAMemberChangesTheProjectsVersion()
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");

        var environment = project.AddEnvironment(0, Guid.NewGuid(), "Production", Subscription, "rg-payments");
        var member = project.AddMember(1, Guid.NewGuid(), Guid.NewGuid());

        Assert.AreEqual(2, project.Version, "A delete that read the project empty must conflict with a child added since.");
        Assert.AreEqual(project.Id, environment.ProjectId);
        Assert.AreEqual(project.Id, member.ProjectId);
    }

    [TestMethod]
    public void EveryChangeReadAtAnOlderVersionIsRefusedAndChangesNothing()
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");
        var environment = project.AddEnvironment(0, Guid.NewGuid(), "Production", Subscription, "rg-payments");
        var member = project.AddMember(1, Guid.NewGuid(), Guid.NewGuid());

        Action[] stale =
        [
            () => project.Rename(0, "Other"),
            () => project.AddEnvironment(0, Guid.NewGuid(), "Test", Subscription, "rg-test"),
            () => project.AddMember(0, Guid.NewGuid(), Guid.NewGuid()),
            () => project.ConfirmDelete(0, environments: 0, members: 0),
            () => environment.Change(1, "Other", Subscription, "rg-other"),
            () => environment.ConfirmVersion(1),
            () => member.ConfirmVersion(1),
        ];

        foreach (var change in stale)
        {
            Assert.AreEqual(ProjectErrorCodes.VersionConflict, Assert.ThrowsExactly<DomainException>(change).Code);
        }

        Assert.AreEqual("Payments|2|Production|rg-payments|0", $"{project.Name}|{project.Version}|{environment.Name}|{environment.ResourceGroup}|{environment.Version}");
    }

    [TestMethod]
    [DataRow(1, 0)]
    [DataRow(0, 1)]
    public void OnlyAnEmptyProjectCanBeDeleted(int environments, int members)
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");

        var error = Assert.ThrowsExactly<DomainException>(() => project.ConfirmDelete(0, environments, members));

        Assert.AreEqual(ProjectErrorCodes.ProjectNotEmpty, error.Code);
    }

    [TestMethod]
    public void AnEnvironmentNeedsASubscriptionAndAGroup()
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");

        Assert.AreEqual(ProjectErrorCodes.SubscriptionInvalid,
            Assert.ThrowsExactly<DomainException>(() => project.AddEnvironment(0, Guid.NewGuid(), "Production", Guid.Empty, "rg-payments")).Code);
        Assert.AreEqual(ProjectErrorCodes.ResourceGroupInvalid,
            Assert.ThrowsExactly<DomainException>(() => project.AddEnvironment(0, Guid.NewGuid(), "Production", Subscription, new string('a', 91))).Code);
        Assert.AreEqual(ProjectErrorCodes.EnvironmentNameInvalid,
            Assert.ThrowsExactly<DomainException>(() => project.AddEnvironment(0, Guid.NewGuid(), " ", Subscription, "rg-payments")).Code);
        Assert.AreEqual(0, project.Version, "A refused environment leaves the project as it was.");
    }

    [TestMethod]
    public void AMemberIsAnEntraObjectId()
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");

        var error = Assert.ThrowsExactly<DomainException>(() => project.AddMember(0, Guid.NewGuid(), Guid.Empty));

        Assert.AreEqual(ProjectErrorCodes.MemberInvalid, error.Code);
        Assert.AreEqual(0, project.Version);
    }

    [TestMethod]
    public void EveryChangeNeedsAKeySoARetryIsRecognised()
    {
        Assert.AreEqual(ProjectErrorCodes.CreationKeyRequired, Assert.ThrowsExactly<DomainException>(() => Project.Create(Guid.Empty, "payments", "Payments")).Code);
        Assert.AreEqual("audit.creation_key_required",
            Assert.ThrowsExactly<DomainException>(() => AuditEntry.ProjectChange(Guid.Empty, AuditEntry.ProjectCreated, 1, AuditSubject.Project, 1, "{}", DateTimeOffset.UnixEpoch)).Code);
    }

    [TestMethod]
    public void AProjectAuditEntryRecordsWhoWhatAndTheChange()
    {
        var key = Guid.NewGuid();

        var entry = AuditEntry.ProjectChange(key, AuditEntry.EnvironmentChanged, 7, AuditSubject.Environment, 12, """{"before":{},"after":{}}""", new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.FromHours(1)));

        Assert.AreEqual($"{key}|project.environment_changed|7|Environment|12|2026-12-06T09:00:00.0000000+00:00",
            $"{entry.CreationKey}|{entry.Action}|{entry.ActorUserId}|{entry.Subject}|{entry.SubjectId}|{entry.OccurredAtUtc:O}");
        Assert.ThrowsExactly<ArgumentException>(() => AuditEntry.ProjectChange(key, AuditEntry.InventoryRemovalApproved, 7, AuditSubject.Project, 1, "{}", DateTimeOffset.UnixEpoch));
    }
}
