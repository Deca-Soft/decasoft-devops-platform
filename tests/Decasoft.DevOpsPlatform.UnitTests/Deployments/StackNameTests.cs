using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;

namespace Decasoft.DevOpsPlatform.UnitTests.Deployments;

[TestClass]
public sealed partial class StackNameTests
{
    [TestMethod]
    public void TheNameIsTheStackPrefixThenProjectEnvironmentIdBlueprintAndInstance()
    {
        var name = StackName.For("billing", 7, "storage-private", "stbilling01");

        Assert.AreEqual("stack-billing-e7-storage-private-stbilling01", name.Value);
    }

    [TestMethod]
    public void TwoBlueprintsWithOneInstanceNameGetTwoStacks()
    {
        Assert.AreNotEqual(StackName.For("billing", 7, "storage-private", "data01"), StackName.For("billing", 7, "web-app", "data01"));
    }

    // docs/06: across projects, two stacks can share a name only when the part after the environment holds an environment segment.
    [TestMethod]
    public void OnlyAnEnvironmentSegmentAfterTheEnvironmentLetsTwoStacksShareAName()
    {
        string[] projectKeys = ["a", "a-e1", "a-e12", "a-e1-e2", "billing"];
        int[] environmentIds = [1, 2, 12, 21];
        string[] blueprintKeys = ["storage-private", "e2", "web"];
        string[] instances = ["x", "e2-x", "x-e1-y", "stbilling01", "e"];
        var stacks = (from projectKey in projectKeys
                      from environmentId in environmentIds
                      from blueprintKey in blueprintKeys
                      from instance in instances
                      select (Tail: $"{blueprintKey}-{instance}", Name: StackName.For(projectKey, environmentId, blueprintKey, instance).Value)).ToList();

        var shared = stacks.GroupBy(stack => stack.Name).Where(group => group.Count() > 1).ToList();

        Assert.IsNotEmpty(shared, "The inputs no longer reach the documented case.");
        Assert.IsTrue(
            shared.All(group => group.Any(stack => EnvironmentSegment().IsMatch(stack.Tail))),
            string.Join(", ", shared.Select(group => group.Key)));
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
        var longest = StackName.For("p", 1, "b", new string('a', StackName.MaxLength - "stack-p-e1-b-".Length));

        Assert.HasCount(StackName.MaxLength, longest.Value);
        Assert.AreEqual(
            DeploymentErrorCodes.StackNameInvalid,
            Refused(() => StackName.For("p", 1, "b", new string('a', StackName.MaxLength - "stack-p-e1-b-".Length + 1))));
    }

    private static string Refused(Action action) => Assert.ThrowsExactly<DomainException>(action).Code;

    [GeneratedRegex(@"\Ae[0-9]+-|-e[0-9]+-", RegexOptions.CultureInvariant)]
    private static partial Regex EnvironmentSegment();
}
