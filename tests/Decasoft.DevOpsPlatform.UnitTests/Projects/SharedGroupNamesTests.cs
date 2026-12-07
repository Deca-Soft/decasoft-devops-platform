using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;

namespace Decasoft.DevOpsPlatform.UnitTests.Projects;

[TestClass]
public sealed class SharedGroupNamesTests
{
    private static readonly string[] Names = ["alpha", "bravo", "charlie", "delta", "echo", "foxtrot", "golf"];

    [TestMethod]
    [DataRow(6, 1, "bravo;charlie;delta;echo;foxtrot", false, DisplayName = "Six projects, the environment's first")]
    [DataRow(6, 6, "alpha;bravo;charlie;delta;echo", false, DisplayName = "Six projects, the environment's last")]
    [DataRow(7, 1, "bravo;charlie;delta;echo;foxtrot", true, DisplayName = "Seven projects, the environment's first")]
    [DataRow(7, 7, "alpha;bravo;charlie;delta;echo", true, DisplayName = "Seven projects, the environment's last")]
    [DataRow(2, 2, "alpha", false, DisplayName = "Two projects")]
    public void AnEnvironmentNamesUpToFiveOtherProjectsAndSaysOthersOnlyWhenMoreExist(int projects, int own, string names, bool more)
    {
        var sharing = SharedGroupNames.OtherThan(own, Listed(projects));

        Assert.AreEqual(names, string.Join(';', sharing.ProjectNames));
        Assert.AreEqual(more, sharing.MoreProjects);
    }

    [TestMethod]
    [DataRow(5, "alpha;bravo;charlie;delta;echo", false)]
    [DataRow(6, "alpha;bravo;charlie;delta;echo", true)]
    [DataRow(7, "alpha;bravo;charlie;delta;echo", true)]
    public void AnInventoryRowNamesUpToFiveProjectsAndSaysOthersOnlyWhenMoreExist(int projects, string names, bool more)
    {
        var sharing = SharedGroupNames.All(Listed(projects));

        Assert.AreEqual(names, string.Join(';', sharing.ProjectNames));
        Assert.AreEqual(more, sharing.MoreProjects);
    }

    // As the repository returns it: projects 1 to n by name, the first ListedMaxCount listed.
    private static SharedGroup Listed(int projects) =>
        new(
            new InventoryGroupKey(Guid.Parse("00000000-0000-0000-0000-0000000000a1"), "rg-test"),
            [.. Names.Take(Math.Min(projects, SharedGroup.ListedMaxCount)).Select((name, i) => new SharingProject(i + 1, name))],
            MoreProjects: projects > SharedGroup.ListedMaxCount);
}
