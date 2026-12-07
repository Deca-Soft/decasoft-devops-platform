namespace Decasoft.DevOpsPlatform.ComponentTests;

[TestClass]
public sealed class ComponentTestRulesTests : ComponentTest
{
    [TestMethod]
    public void EveryTestClassInheritsComponentTestSoAnUnansweredCallFailsIt()
    {
        var testClasses = typeof(ComponentTest).Assembly.GetTypes().Where(type => type.IsDefined(typeof(TestClassAttribute), inherit: false)).ToArray();

        var skipping = testClasses.Where(type => !type.IsSubclassOf(typeof(ComponentTest))).Select(type => type.Name).ToArray();

        Assert.IsNotEmpty(testClasses);
        Assert.IsEmpty(skipping, $"{string.Join(", ", skipping)} skip ComponentTest's cleanup, so a call the test gave no answer for could pass unseen.");
    }
}
