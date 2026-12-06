namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
public sealed class CIOptInConditionGuardTests
{
    [TestMethod]
    public void EveryLocalOnlyClassHereRunsInCIOnlyWhenTheEndToEndTestsAreAskedFor()
    {
        var localOnly = CIOptInConditionAttribute.LocalOnlyClasses(typeof(CIOptInConditionGuardTests).Assembly);

        Assert.IsNotEmpty(localOnly);
        Assert.IsEmpty(localOnly.Select(type => CIOptInConditionAttribute.GuardProblem(type, EndToEnd.EnabledVariable)).OfType<string>());
    }
}
