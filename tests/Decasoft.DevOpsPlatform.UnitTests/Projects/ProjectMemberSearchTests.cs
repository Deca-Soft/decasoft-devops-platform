using Decasoft.DevOpsPlatform.Application.Projects;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.UnitTests.Security;

namespace Decasoft.DevOpsPlatform.UnitTests.Projects;

[TestClass]
public sealed class ProjectMemberSearchTests
{
    private static readonly Guid Ana = Guid.Parse("0f6b2a9e-1c3d-4e5f-8a7b-9c0d1e2f3a4b");

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task AnAdminsTermIsSearchedTrimmedAndEachPersonComesWithNameAndEmail()
    {
        var directory = new ScriptedPeople(new EntraPerson(Ana, "Ana Torres", "ana@contoso.example", "ana.torres@contoso.example"));

        var people = await Search(directory, AppRoles.Admin).SearchPeopleAsync("  ana ", TestContext.CancellationToken);

        Assert.AreEqual("ana", Assert.ContainsSingle(directory.Terms));
        Assert.AreEqual(new PersonDto(Ana, "Ana Torres", "ana@contoso.example"), Assert.ContainsSingle(people));
    }

    [TestMethod]
    public async Task APersonWithoutMailIsShownWithTheirUserPrincipalName()
    {
        var directory = new ScriptedPeople(new EntraPerson(Ana, "Ana Torres", null, "ana.torres@contoso.example"));

        var person = Assert.ContainsSingle(await Search(directory, AppRoles.Admin).SearchPeopleAsync("ana", TestContext.CancellationToken));

        Assert.AreEqual("ana.torres@contoso.example", person.Email);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("an")]
    [DataRow("  an  ")]
    public async Task ATermShorterThanThreeCharactersNeverReachesEntra(string term)
    {
        var directory = new ScriptedPeople(new EntraPerson(Ana, "Ana Torres", null, null));

        var people = await Search(directory, AppRoles.Admin).SearchPeopleAsync(term, TestContext.CancellationToken);

        Assert.IsEmpty(people);
        Assert.IsEmpty(directory.Terms);
    }

    [TestMethod]
    public async Task ATermLongerThanTheCapNeverReachesEntra()
    {
        var directory = new ScriptedPeople(new EntraPerson(Ana, "Ana Torres", null, null));

        var people = await Search(directory, AppRoles.Admin).SearchPeopleAsync(new string('a', ProjectMemberSearch.MaxTermLength + 1), TestContext.CancellationToken);

        Assert.IsEmpty(people);
        Assert.IsEmpty(directory.Terms);
    }

    [TestMethod]
    public async Task NoMoreThanTenPeopleAreReturnedWhateverThePortAnswers()
    {
        var directory = new ScriptedPeople([.. Enumerable.Range(1, 12).Select(i => new EntraPerson(Guid.NewGuid(), $"Person {i}", null, null))]);

        var people = await Search(directory, AppRoles.Admin).SearchPeopleAsync("person", TestContext.CancellationToken);

        Assert.HasCount(10, people);
    }

    [TestMethod]
    [DataRow(AppRoles.Requester)]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.Viewer)]
    public async Task AnyoneButAnAdminIsRefusedBeforeEntraIsAsked(string role)
    {
        var directory = new ScriptedPeople(new EntraPerson(Ana, "Ana Torres", null, null));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => Search(directory, role).SearchPeopleAsync("ana", TestContext.CancellationToken));

        Assert.AreEqual(AuthErrorCodes.Forbidden, error.Code);
        Assert.IsEmpty(directory.Terms);
    }

    [TestMethod]
    public async Task ADirectoryFailureReachesThePage()
    {
        var directory = new ScriptedPeople { Failure = new EntraDirectoryException(EntraDirectoryFailure.ErrorStatus, 503) };

        var error = await Assert.ThrowsExactlyAsync<EntraDirectoryException>(() => Search(directory, AppRoles.Admin).SearchPeopleAsync("ana", TestContext.CancellationToken));

        Assert.AreEqual(503, error.StatusCode);
    }

    private static ProjectMemberSearch Search(ScriptedPeople directory, string role) =>
        new(directory, new RoleAuthorizer(new FakeCurrentUser(role)));

    private sealed class ScriptedPeople(params EntraPerson[] people) : IEntraPeopleSearch
    {
        public List<string> Terms { get; } = [];

        public Exception? Failure { get; init; }

        public Task<IReadOnlyList<EntraPerson>> SearchAsync(string term, CancellationToken cancellationToken)
        {
            Terms.Add(term);
            return Failure is { } failure ? Task.FromException<IReadOnlyList<EntraPerson>>(failure) : Task.FromResult<IReadOnlyList<EntraPerson>>(people);
        }
    }
}
