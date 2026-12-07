using System.Reflection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

[TestClass]
public sealed class CIOptInConditionTests
{
    [TestMethod]
    public void ALocalRunRunsWithoutTheVariable() => Assert.IsTrue(CIOptInConditionAttribute.Runs(inCI: false, optIn: null));

    [TestMethod]
    public void ACIRunWithoutTheVariableSkips() => Assert.IsFalse(CIOptInConditionAttribute.Runs(inCI: true, optIn: null));

    [TestMethod]
    public void ACIRunWithTheVariableSetToOneRuns() => Assert.IsTrue(CIOptInConditionAttribute.Runs(inCI: true, optIn: "1"));

    [TestMethod]
    [DataRow("")]
    [DataRow("0")]
    [DataRow("true")]
    [DataRow(" 1")]
    public void ACIRunWithAnyOtherValueSkips(string optIn) => Assert.IsFalse(CIOptInConditionAttribute.Runs(inCI: true, optIn));

    [TestMethod]
    public void TheSkipMessageNamesTheVariableAndNoPipeline() =>
        Assert.AreEqual("Runs in CI only when X=1.", new CIOptInConditionAttribute("X").IgnoreMessage);

    [TestMethod]
    public void EveryLocalOnlyClassHereRunsInCIOnlyWhenTheSqlTestsAreAskedFor()
    {
        var localOnly = CIOptInConditionAttribute.LocalOnlyClasses(typeof(CIOptInConditionTests).Assembly);

        Assert.IsNotEmpty(localOnly);
        Assert.IsEmpty(localOnly.Select(type => CIOptInConditionAttribute.GuardProblem(type, TestSqlServer.EnabledVariable)).OfType<string>());
    }

    [TestMethod]
    public void TheGuardAcceptsAClassWithOnlyTheOptInForItsVariable() =>
        Assert.IsNull(CIOptInConditionAttribute.GuardProblem(typeof(OptInOnly), "X"));

    [TestMethod]
    public void TheGuardRefusesAClassThatAlsoKeepsCIConditionExclude() =>
        Assert.Contains("also carries [CICondition]", CIOptInConditionAttribute.GuardProblem(typeof(OptInAndExclude), "X") ?? string.Empty);

    [TestMethod]
    public void TheGuardRefusesAClassWithoutTheOptIn() =>
        Assert.Contains("needs [CIOptInCondition(X)]", CIOptInConditionAttribute.GuardProblem(typeof(ExcludeOnly), "X") ?? string.Empty);

    [TestMethod]
    public void TheGuardRefusesAnOptInForAnotherVariable() =>
        Assert.IsNotNull(CIOptInConditionAttribute.GuardProblem(typeof(OptInOnly), "Y"));

    [TestMethod]
    public void TheGuardAcceptsAnOptInForAnyOfSeveralAllowedVariables() =>
        Assert.IsNull(CIOptInConditionAttribute.GuardProblem(typeof(OptInOnly), "Y", "X"));

    [TestMethod]
    public void TheGuardRefusesAnOptInForNoneOfSeveralAllowedVariablesAndNamesThemAll() =>
        Assert.Contains("needs [CIOptInCondition(Y or Z)]", CIOptInConditionAttribute.GuardProblem(typeof(OptInOnly), "Y", "Z") ?? string.Empty);

    [TestMethod]
    public void TheGuardStillRefusesCIConditionBesideAnAllowedOptInAmongSeveral() =>
        Assert.Contains("also carries [CICondition]", CIOptInConditionAttribute.GuardProblem(typeof(OptInAndExclude), "Y", "X") ?? string.Empty);

    // Shapes for the guard to read, never run, so they are not test classes.
#pragma warning disable MSTEST0041
    [CIOptInCondition("X")]
    private sealed class OptInOnly;

    [CIOptInCondition("X")]
    [CICondition(ConditionMode.Exclude)]
    private sealed class OptInAndExclude;

    [CICondition(ConditionMode.Exclude)]
    private sealed class ExcludeOnly;
#pragma warning restore MSTEST0041
}
