using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;

namespace Decasoft.DevOpsPlatform.UnitTests.Deployments;

[TestClass]
public sealed class StackNameTests
{
    [TestMethod]
    public void TheNameIsTheStackPrefixThenProjectEnvironmentIdBlueprintAndInstance()
    {
        var name = StackName.For("billing", 7, "storage-private", "stbilling01");

        Assert.AreEqual("stack-billing.e7.storage-private.stbilling01", name.Value);
    }

    [TestMethod]
    public void TwoBlueprintsWithOneInstanceNameGetTwoStacks()
    {
        Assert.AreNotEqual(StackName.For("billing", 7, "storage-private", "data01"), StackName.For("billing", 7, "web-app", "data01"));
    }

    // docs/06: no segment holds the dot between segments, so two different inputs never share a name.
    [TestMethod]
    public void NoTwoDifferentInputsShareAName()
    {
        string[] projectKeys = ["a", "a-e1", "a-e12", "a-e1-e2", "a-e1-storage-private-x", "billing"];
        int[] environmentIds = [1, 2, 12, 21];
        string[] blueprintKeys = ["storage-private", "storage", "private", "e2", "web"];
        string[] instances = ["x", "e2-x", "x-e1-y", "x-e2-storage-private-y", "private-x", "stbilling01", "e", "y"];
        var stacks = (from projectKey in projectKeys
                      from environmentId in environmentIds
                      from blueprintKey in blueprintKeys
                      from instance in instances
                      select StackName.For(projectKey, environmentId, blueprintKey, instance).Value).ToList();

        var shared = stacks.GroupBy(name => name, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1).Select(group => group.Key).ToList();

        Assert.HasCount(projectKeys.Length * environmentIds.Length * blueprintKeys.Length * instances.Length, stacks);
        Assert.IsEmpty(shared, string.Join(", ", shared));
    }

    [TestMethod]
    public void AProjectKeyThatEndsLikeAnotherStacksTailGetsItsOwnName()
    {
        var first = StackName.For("a", 1, "storage-private", "x-e2-storage-private-y");
        var second = StackName.For("a-e1-storage-private-x", 2, "storage-private", "y");

        Assert.AreNotEqual(first.Value, second.Value);
    }

    // The name reaches the deployment script, so only letters, digits and inner hyphens get in.
    [TestMethod]
    [DataRow("")]
    [DataRow("-dev")]
    [DataRow("dev-")]
    [DataRow("has space")]
    [DataRow("quote'")]
    [DataRow("dollar$x")]
    [DataRow("back`tick")]
    [DataRow("dev\n")]
    [DataRow("a.b")]
    [DataRow("a_b")]
    [DataRow("señal")]
    public void AProjectKeyBlueprintKeyOrInstanceThatIsNotLettersDigitsAndInnerHyphensIsRefused(string segment)
    {
        var codes = new[]
        {
            Refused(() => StackName.For(segment, 7, "storage-private", "stbilling01")),
            Refused(() => StackName.For("billing", 7, segment, "stbilling01")),
            Refused(() => StackName.For("billing", 7, "storage-private", segment)),
        };

        Assert.IsTrue(codes.All(code => code == DeploymentErrorCodes.StackNameInvalid), string.Join(", ", codes));
        Assert.IsFalse(StackName.IsSegment(segment));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    [DataRow(int.MinValue)]
    public void AnEnvironmentIdBelowOneIsRefused(int environmentId)
    {
        Assert.AreEqual(DeploymentErrorCodes.StackNameInvalid, Refused(() => StackName.For("billing", environmentId, "storage-private", "stbilling01")));
    }

    [TestMethod]
    public void ANameOfNinetyCharactersIsAcceptedAndOneMoreIsRefused()
    {
        var longest = StackName.For("p", 1, "b", new string('a', StackName.MaxLength - "stack-p.e1.b.".Length));

        Assert.HasCount(StackName.MaxLength, longest.Value);
        Assert.AreEqual(
            DeploymentErrorCodes.StackNameInvalid,
            Refused(() => StackName.For("p", 1, "b", new string('a', StackName.MaxLength - "stack-p.e1.b.".Length + 1))));
    }

    [TestMethod]
    public void TheLongestInstanceIsWhatTheNameLeavesForItAndOneMoreIsRefused()
    {
        var longest = StackName.MaxInstanceLength("devopsapp", 1, "sql-database-private");

        Assert.AreEqual(50, longest);
        Assert.HasCount(StackName.MaxLength, StackName.For("devopsapp", 1, "sql-database-private", new string('a', longest)).Value);
        Assert.AreEqual(DeploymentErrorCodes.StackNameInvalid, Refused(() => StackName.For("devopsapp", 1, "sql-database-private", new string('a', longest + 1))));
    }

    private static string Refused(Action action) => Assert.ThrowsExactly<DomainException>(action).Code;
}
