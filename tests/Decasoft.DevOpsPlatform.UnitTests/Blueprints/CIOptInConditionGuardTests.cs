using Decasoft.DevOpsPlatform.IntegrationTests;

namespace Decasoft.DevOpsPlatform.UnitTests.Blueprints;

[TestClass]
public sealed class CIOptInConditionGuardTests
{
    [TestMethod]
    public void EveryLocalOnlyClassHereRunsInCIOnlyWhenTheBicepTestsAreAskedFor()
    {
        var localOnly = CIOptInConditionAttribute.LocalOnlyClasses(typeof(CIOptInConditionGuardTests).Assembly);

        Assert.IsNotEmpty(localOnly);
        Assert.IsEmpty(localOnly.Select(type => CIOptInConditionAttribute.GuardProblem(type, BlueprintFiles.BicepTestsVariable)).OfType<string>());
    }
}
