namespace Decasoft.DevOpsPlatform.FunctionalTests;

[TestClass]
public sealed class CIOptInConditionGuardTests
{
    [TestMethod]
    public void EveryLocalOnlyClassHereRunsInCIOnlyWhenTheFunctionalTestsAreAskedFor()
    {
        var localOnly = CIOptInConditionAttribute.LocalOnlyClasses(typeof(CIOptInConditionGuardTests).Assembly);

        string[] problems = [.. localOnly.Select(type => CIOptInConditionAttribute.GuardProblem(type, Functional.EnabledVariable)).OfType<string>()];

        Assert.IsNotEmpty(localOnly);
        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }
}
