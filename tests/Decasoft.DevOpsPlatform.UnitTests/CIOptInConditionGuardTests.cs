using Decasoft.DevOpsPlatform.IntegrationTests;
using Decasoft.DevOpsPlatform.UnitTests.Secrets;

namespace Decasoft.DevOpsPlatform.UnitTests;

[TestClass]
public sealed class CIOptInConditionGuardTests
{
    [TestMethod]
    public void EveryLocalOnlyClassHereRunsInCIOnlyWhenTheTimingTestsAreAskedFor()
    {
        var localOnly = CIOptInConditionAttribute.LocalOnlyClasses(typeof(CIOptInConditionGuardTests).Assembly);

        Assert.IsNotEmpty(localOnly);
        Assert.IsEmpty(localOnly.Select(type => CIOptInConditionAttribute.GuardProblem(type, ScanCostTests.EnabledVariable)).OfType<string>());
    }
}
