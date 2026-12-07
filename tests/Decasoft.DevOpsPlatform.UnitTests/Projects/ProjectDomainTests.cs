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
    [DataRow("pay\u202Ements")]
    [DataRow("pay\u200Bments")]
    [DataRow("pay\u0007ments")]
    [DataRow("payments\n")]
    public void AKeyThatIsNotAShortLowerCaseSlugIsRefused(string key)
    {
        var error = Assert.ThrowsExactly<DomainException>(() => Project.Create(Guid.NewGuid(), key, "Payments"));

        Assert.AreEqual(ProjectErrorCodes.KeyInvalid, error.Code);
    }

    [TestMethod]
    [DataRow("Pay\u202Ements", DisplayName = "Right-to-left override (Cf)")]
    [DataRow("Pay\u2066ments\u2069", DisplayName = "Left-to-right isolate (Cf)")]
    [DataRow("Pay\u200Bments", DisplayName = "Zero-width space (Cf)")]
    [DataRow("Pay\u00ADments", DisplayName = "Soft hyphen (Cf)")]
    [DataRow("Pay\u0007ments", DisplayName = "Bell (Cc)")]
    [DataRow("Pay\u0085ments", DisplayName = "Next line (Cc)")]
    [DataRow("Pay\U000E0041ments", DisplayName = "Tag letter, outside the BMP (Cf)")]
    public void ANameWithAControlOrFormatCharacterIsRefused(string name)
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");

        Assert.AreEqual(ProjectErrorCodes.NameInvalid, Assert.ThrowsExactly<DomainException>(() => Project.Create(Guid.NewGuid(), "billing", name)).Code);
        Assert.AreEqual(ProjectErrorCodes.NameInvalid, Assert.ThrowsExactly<DomainException>(() => project.Rename(0, name)).Code);
        Assert.AreEqual(ProjectErrorCodes.EnvironmentNameInvalid,
            Assert.ThrowsExactly<DomainException>(() => project.AddEnvironment(0, Guid.NewGuid(), name, Subscription, "rg-payments", EnvironmentKind.Prod, true)).Code);
        Assert.AreEqual("Payments|0", $"{project.Name}|{project.Version}");
    }

    [TestMethod]
    [DataRow("P\u0430yments", DisplayName = "Latin with a Cyrillic a")]
    [DataRow("Payments \u03A9", DisplayName = "Latin and Greek")]
    [DataRow("\u041F\u043B\u0430\u0442\u0435\u0436\u0438 \u03B1", DisplayName = "Cyrillic and Greek")]
    [DataRow("Payments \u10D0", DisplayName = "Latin and Georgian")]
    [DataRow("Pay\u0570ents", DisplayName = "Latin with an Armenian h")]
    [DataRow("Pay\u1D26ments", DisplayName = "Latin with Greek small capital gamma, U+1D26")]
    [DataRow("Pay\u1D2Aments", DisplayName = "Latin with Greek small capital psi, U+1D2A")]
    [DataRow("Pay\u1D2Bments", DisplayName = "Latin with Cyrillic small capital el, U+1D2B")]
    [DataRow("Pay\u1D5Dments", DisplayName = "Latin with modifier small beta, U+1D5D")]
    [DataRow("Pay\u1D61ments", DisplayName = "Latin with modifier small chi, U+1D61")]
    [DataRow("Pay\u1D66ments", DisplayName = "Latin with Greek subscript beta, U+1D66")]
    [DataRow("Pay\u1D6Aments", DisplayName = "Latin with Greek subscript chi, U+1D6A")]
    [DataRow("Pay\u1D78ments", DisplayName = "Latin with modifier Cyrillic en, U+1D78")]
    [DataRow("Pay\u1DBFments", DisplayName = "Latin with modifier small theta, U+1DBF")]
    [DataRow("Pay\uAB65ments", DisplayName = "Latin with Greek small capital omega, U+AB65")]
    public void ANameMixingLettersOfTwoScriptsIsRefused(string name)
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");

        Assert.AreEqual(ProjectErrorCodes.NameInvalid, Assert.ThrowsExactly<DomainException>(() => Project.Create(Guid.NewGuid(), "billing", name)).Code);
        Assert.AreEqual(ProjectErrorCodes.NameInvalid, Assert.ThrowsExactly<DomainException>(() => project.Rename(0, name)).Code);
        Assert.AreEqual(ProjectErrorCodes.EnvironmentNameInvalid,
            Assert.ThrowsExactly<DomainException>(() => project.AddEnvironment(0, Guid.NewGuid(), name, Subscription, "rg-payments", EnvironmentKind.Prod, true)).Code);
    }

    [TestMethod]
    [DataRow("Payments EU-2 (prod)", DisplayName = "Latin with digits and punctuation")]
    [DataRow("Hawai\u02BCi", DisplayName = "Latin with the modifier apostrophe, U+02BC")]
    [DataRow("\u041F\u02BC\u044F\u0442\u044C", DisplayName = "Cyrillic with the modifier apostrophe, U+02BC")]
    [DataRow("\u041F\u043B\u0430\u0442\u0435\u0436\u0438 2", DisplayName = "Cyrillic only")]
    [DataRow("\u03A0\u03BB\u03B7\u03C1\u03C9\u03BC\u03AD\u03C2", DisplayName = "Greek only")]
    [DataRow("Pagos se\u0301ptimo", DisplayName = "Latin with a combining accent")]
    [DataRow("\u65E5\u672C\u306E\u30D7\u30ED", DisplayName = "Han, Hiragana and Katakana: Japanese")]
    [DataRow("ERP \u652F\u4ED8", DisplayName = "Latin and Han")]
    [DataRow("\uFF30\uFF41\uFF59", DisplayName = "Full-width Latin")]
    public void ANameInOneScriptOrAnAllowedCombinationIsAccepted(string name)
    {
        var project = Project.Create(Guid.NewGuid(), "payments", name);

        Assert.AreEqual(name, project.Name);
        Assert.AreEqual(name, project.AddEnvironment(0, Guid.NewGuid(), name, Subscription, "rg-payments", EnvironmentKind.Prod, true).Name);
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

        var environment = project.AddEnvironment(0, Guid.NewGuid(), "Production", Subscription, "rg-payments", EnvironmentKind.Prod, true);
        var member = project.AddMember(1, Guid.NewGuid(), Guid.NewGuid());

        Assert.AreEqual(2, project.Version, "A delete that read the project empty must conflict with a child added since.");
        Assert.AreEqual(project.Id, environment.ProjectId);
        Assert.AreEqual(project.Id, member.ProjectId);
    }

    [TestMethod]
    public void EveryChangeReadAtAnOlderVersionIsRefusedAndChangesNothing()
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");
        var environment = project.AddEnvironment(0, Guid.NewGuid(), "Production", Subscription, "rg-payments", EnvironmentKind.Prod, true);
        var member = project.AddMember(1, Guid.NewGuid(), Guid.NewGuid());

        Action[] stale =
        [
            () => project.Rename(0, "Other"),
            () => project.AddEnvironment(0, Guid.NewGuid(), "Test", Subscription, "rg-test", EnvironmentKind.Prod, true),
            () => project.AddMember(0, Guid.NewGuid(), Guid.NewGuid()),
            () => project.ConfirmDelete(0, environments: 0, members: 0),
            () => environment.Change(1, "Other", Subscription, "rg-other", EnvironmentKind.Prod, true, hasOpenChangeRequests: false),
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
    public void AnEnvironmentWithChangeRequestsIsKept()
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");
        var environment = project.AddEnvironment(0, Guid.NewGuid(), "Production", Subscription, "rg-payments", EnvironmentKind.Prod, true);

        var error = Assert.ThrowsExactly<DomainException>(() => environment.ConfirmRemove(environment.Version, hasChangeRequests: true));
        var stale = Assert.ThrowsExactly<DomainException>(() => environment.ConfirmRemove(environment.Version + 1, hasChangeRequests: false));
        environment.ConfirmRemove(environment.Version, hasChangeRequests: false);

        Assert.AreEqual($"{ProjectErrorCodes.EnvironmentHasChangeRequests}|{DomainErrorKind.Rule}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual(ProjectErrorCodes.VersionConflict, stale.Code);
    }

    [TestMethod]
    public void AnEnvironmentNeedsASubscriptionAndAGroup()
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");

        Assert.AreEqual(ProjectErrorCodes.SubscriptionInvalid,
            Assert.ThrowsExactly<DomainException>(() => project.AddEnvironment(0, Guid.NewGuid(), "Production", Guid.Empty, "rg-payments", EnvironmentKind.Prod, true)).Code);
        Assert.AreEqual(ProjectErrorCodes.ResourceGroupInvalid,
            Assert.ThrowsExactly<DomainException>(() => project.AddEnvironment(0, Guid.NewGuid(), "Production", Subscription, new string('a', 91), EnvironmentKind.Prod, true)).Code);
        Assert.AreEqual(ProjectErrorCodes.EnvironmentNameInvalid,
            Assert.ThrowsExactly<DomainException>(() => project.AddEnvironment(0, Guid.NewGuid(), " ", Subscription, "rg-payments", EnvironmentKind.Prod, true)).Code);
        Assert.AreEqual(0, project.Version, "A refused environment leaves the project as it was.");
    }

    [TestMethod]
    [DataRow(EnvironmentKind.Dev, false)]
    [DataRow(EnvironmentKind.Dev, true)]
    [DataRow(EnvironmentKind.Test, true)]
    [DataRow(EnvironmentKind.Other, false)]
    [DataRow(EnvironmentKind.Prod, true)]
    public void AnEnvironmentKeepsItsKindAndWhetherItIsProductionWhenAddedOrChanged(EnvironmentKind kind, bool isProduction)
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");

        var added = project.AddEnvironment(0, Guid.NewGuid(), "Payments", Subscription, "rg-payments", kind, isProduction);
        var changed = project.AddEnvironment(1, Guid.NewGuid(), "Billing", Subscription, "rg-billing", EnvironmentKind.Prod, true);
        changed.Change(0, "Billing", Subscription, "rg-billing", kind, isProduction, hasOpenChangeRequests: false);

        Assert.AreEqual($"{kind}|{isProduction}", $"{added.Kind}|{added.IsProduction}");
        Assert.AreEqual($"{kind}|{isProduction}|1", $"{changed.Kind}|{changed.IsProduction}|{changed.Version}");
    }

    // Fail closed: an Admin may make any environment production, never take it away from a Prod one.
    [TestMethod]
    public void AProdEnvironmentThatIsNotProductionIsRefused()
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");
        var environment = project.AddEnvironment(0, Guid.NewGuid(), "Test", Subscription, "rg-test", EnvironmentKind.Test, false);

        var added = Assert.ThrowsExactly<DomainException>(() => project.AddEnvironment(1, Guid.NewGuid(), "Production", Subscription, "rg-payments", EnvironmentKind.Prod, false));
        var changed = Assert.ThrowsExactly<DomainException>(() => environment.Change(0, "Test", Subscription, "rg-test", EnvironmentKind.Prod, false, hasOpenChangeRequests: false));

        Assert.AreEqual($"{ProjectErrorCodes.EnvironmentKindInvalid}|{DomainErrorKind.Validation}", $"{added.Code}|{added.Kind}");
        Assert.AreEqual(ProjectErrorCodes.EnvironmentKindInvalid, changed.Code);
        Assert.AreEqual($"1|{EnvironmentKind.Test}|False|0", $"{project.Version}|{environment.Kind}|{environment.IsProduction}|{environment.Version}", "A refused change leaves both as they were.");
    }

    // Otherwise an edit could take a request's environment out of production, or move its stack, after the request was made.
    [TestMethod]
    [DataRow(EnvironmentKind.Dev, false, "rg-payments", false, DisplayName = "Prod to Dev, not production")]
    [DataRow(EnvironmentKind.Other, false, "rg-payments", false, DisplayName = "Prod to Other, not production")]
    [DataRow(EnvironmentKind.Prod, true, "rg-payments-2", false, DisplayName = "Another resource group")]
    [DataRow(EnvironmentKind.Prod, true, "rg-payments", true, DisplayName = "Another subscription")]
    public void AnEnvironmentWithOpenChangeRequestsKeepsItsProductionFlagAndItsGroup(EnvironmentKind kind, bool isProduction, string resourceGroup, bool otherSubscription)
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");
        var environment = project.AddEnvironment(0, Guid.NewGuid(), "Production", Subscription, "rg-payments", EnvironmentKind.Prod, true);
        var subscription = otherSubscription ? Guid.Parse("00000000-0000-0000-0000-0000000000b2") : Subscription;

        var error = Assert.ThrowsExactly<DomainException>(() =>
            environment.Change(0, "Production", subscription, resourceGroup, kind, isProduction, hasOpenChangeRequests: true));
        var unchanged = $"{environment.Kind}|{environment.IsProduction}|{environment.ResourceGroup}|{environment.SubscriptionId}|{environment.Version}";
        environment.Change(0, "Production", subscription, resourceGroup, kind, isProduction, hasOpenChangeRequests: false);

        Assert.AreEqual($"{ProjectErrorCodes.EnvironmentHasOpenChangeRequests}|{DomainErrorKind.Rule}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual($"{EnvironmentKind.Prod}|True|rg-payments|{Subscription}|0", unchanged, "A refused change leaves the environment as it was.");
        Assert.AreEqual($"{kind}|{isProduction}|{resourceGroup}|{subscription}|1", $"{environment.Kind}|{environment.IsProduction}|{environment.ResourceGroup}|{environment.SubscriptionId}|{environment.Version}",
            "With no open request the same change is saved.");
    }

    [TestMethod]
    public void AnEnvironmentWithOpenChangeRequestsMayBeRenamedOrMovedBetweenProductionKinds()
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");
        var environment = project.AddEnvironment(0, Guid.NewGuid(), "Testing", Subscription, "rg-payments", EnvironmentKind.Test, true);

        environment.Change(0, "Payments", Subscription, "rg-payments", EnvironmentKind.Prod, true, hasOpenChangeRequests: true);
        environment.Change(1, "Payments", Subscription, "RG-Payments", EnvironmentKind.Other, true, hasOpenChangeRequests: true);

        Assert.AreEqual($"Payments|{EnvironmentKind.Other}|True|RG-Payments|2", $"{environment.Name}|{environment.Kind}|{environment.IsProduction}|{environment.ResourceGroup}|{environment.Version}",
            "The group's name in another case is the same group: Azure names ignore case.");
    }

    // A request approved once outside production would otherwise stay approved, on that one approval, in production.
    [TestMethod]
    public void AnEnvironmentWithOpenChangeRequestsCanNotBeMadeProduction()
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");
        var environment = project.AddEnvironment(0, Guid.NewGuid(), "Testing", Subscription, "rg-payments", EnvironmentKind.Test, false);

        var error = Assert.ThrowsExactly<DomainException>(() =>
            environment.Change(0, "Testing", Subscription, "rg-payments", EnvironmentKind.Test, true, hasOpenChangeRequests: true));
        var unchanged = $"{environment.IsProduction}|{environment.Version}";
        environment.Change(0, "Testing", Subscription, "rg-payments", EnvironmentKind.Test, true, hasOpenChangeRequests: false);

        Assert.AreEqual($"{ProjectErrorCodes.EnvironmentHasOpenChangeRequests}|{DomainErrorKind.Rule}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual("False|0", unchanged);
        Assert.AreEqual("True|1", $"{environment.IsProduction}|{environment.Version}", "With no open request the same change is saved.");
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(5)]
    public void AKindThatIsNotOneOfTheFourIsRefused(int kind)
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");

        var error = Assert.ThrowsExactly<DomainException>(() => project.AddEnvironment(0, Guid.NewGuid(), "Production", Subscription, "rg-payments", (EnvironmentKind)kind, true));

        Assert.AreEqual(ProjectErrorCodes.EnvironmentKindInvalid, error.Code);
    }

    [TestMethod]
    public void OnlyAProdEnvironmentIsProductionByDefault()
    {
        var defaults = Enum.GetValues<EnvironmentKind>().Select(kind => $"{kind}:{ProjectEnvironment.IsProductionByDefault(kind)}");

        Assert.AreEqual("Dev:False Test:False Prod:True Other:False", string.Join(' ', defaults));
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
    public void AMemberPickedFromTheDirectoryKeepsTheNameAndEmailItWasPickedWith()
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");

        var member = project.AddMember(0, Guid.NewGuid(), Guid.NewGuid(), " Ana Torres ", " ana@contoso.example ");

        Assert.AreEqual("Ana Torres|ana@contoso.example", $"{member.DisplayName}|{member.Email}");
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    public void AMemberAddedByObjectIdAloneHasNoNameOrEmail(string? blank)
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");

        var member = project.AddMember(0, Guid.NewGuid(), Guid.NewGuid(), blank, blank);

        Assert.IsNull(member.DisplayName);
        Assert.IsNull(member.Email);
    }

    // The name and email come from the directory and are shown beside the member's actions: control and format characters (bidi
    // overrides, zero-width spaces) are refused. Look-alike letters and other filler characters are not caught here.
    [TestMethod]
    [DataRow("Ana\u202ETorres", null, DisplayName = "Right-to-left override in the name")]
    [DataRow("Ana\u0007", null, DisplayName = "Control character in the name")]
    [DataRow(null, "ana\u200B@contoso.example", DisplayName = "Zero-width space in the email")]
    [DataRow("long name", null, DisplayName = "Name over 256 characters")]
    [DataRow(null, "long email", DisplayName = "Email over 320 characters")]
    public void ANameOrEmailThatCannotBeShownSafelyIsRefused(string? name, string? email)
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");
        name = name == "long name" ? new string('a', ProjectMember.DisplayNameMaxLength + 1) : name;
        email = email == "long email" ? new string('a', ProjectMember.EmailMaxLength + 1) : email;

        var error = Assert.ThrowsExactly<DomainException>(() => project.AddMember(0, Guid.NewGuid(), Guid.NewGuid(), name, email));

        Assert.AreEqual(ProjectErrorCodes.MemberSnapshotInvalid, error.Code);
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
