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
    public void EveryLocalOnlyClassHereRunsInCIOnlyWhenTheSqlTestsAreAskedFor()
    {
        var localOnly = typeof(CIOptInConditionTests).Assembly.GetTypes()
            .Where(type => type.GetCustomAttributes<TestCategoryAttribute>().Any(category => category.TestCategories.Contains("LocalOnly")))
            .ToList();

        Assert.IsNotEmpty(localOnly);
        foreach (var type in localOnly)
        {
            Assert.AreEqual(TestSqlServer.EnabledVariable, type.GetCustomAttribute<CIOptInConditionAttribute>()?.Variable, type.Name);
        }
    }
}
