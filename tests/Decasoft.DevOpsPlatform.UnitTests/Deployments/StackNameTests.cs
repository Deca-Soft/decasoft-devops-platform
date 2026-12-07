using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;

namespace Decasoft.DevOpsPlatform.UnitTests.Deployments;

[TestClass]
public sealed class StackNameTests
{
    [TestMethod]
    public void TheNameIsTheStackPrefixThenProjectEnvironmentAndInstance()
    {
        var name = StackName.For("billing", "Prod-West", "stbilling01");

        Assert.AreEqual("stack-billing-Prod-West-stbilling01", name.Value);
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
    public void ASegmentThatIsNotLettersDigitsAndInnerHyphensIsRefused(string segment)
    {
        var codes = new[]
        {
            Refused(() => StackName.For(segment, "dev", "stbilling01")),
            Refused(() => StackName.For("billing", segment, "stbilling01")),
            Refused(() => StackName.For("billing", "dev", segment)),
        };

        Assert.IsTrue(codes.All(code => code == DeploymentErrorCodes.StackNameInvalid), string.Join(", ", codes));
        Assert.IsFalse(StackName.IsSegment(segment));
    }

    [TestMethod]
    public void ANameOfNinetyCharactersIsAcceptedAndOneMoreIsRefused()
    {
        var longest = StackName.For("p", "e", new string('a', StackName.MaxLength - "stack-p-e-".Length));

        Assert.HasCount(StackName.MaxLength, longest.Value);
        Assert.AreEqual(
            DeploymentErrorCodes.StackNameInvalid,
            Refused(() => StackName.For("p", "e", new string('a', StackName.MaxLength - "stack-p-e-".Length + 1))));
    }

    private static string Refused(Action action) => Assert.ThrowsExactly<DomainException>(action).Code;
}
