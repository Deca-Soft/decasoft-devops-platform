namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed class TestAuthenticationGuardTests
{
    [TestMethod]
    [DataRow("Development")]
    [DataRow("Production")]
    [DataRow("Staging")]
    public void TheHostRefusesToStartWithATestSchemeOutsideTesting(string environment)
    {
        using var factory = new WebHostFactory(environment, useTestAuthentication: true);

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient());

        Assert.Contains("'Test' comes from a test assembly", exception.Message);
    }

    [TestMethod]
    [DataRow("Development")]
    [DataRow("Production")]
    public void TheHostStartsOutsideTestingWithoutATestScheme(string environment)
    {
        using var factory = new WebHostFactory(environment);

        using var client = factory.CreateHttpsClient();

        Assert.IsNotNull(client);
    }
}
