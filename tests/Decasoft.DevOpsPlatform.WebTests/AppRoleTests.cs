using System.Net;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed class AppRoleTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow("Requester")]
    [DataRow("Approver")]
    [DataRow("BackupApprover")]
    [DataRow("Viewer")]
    [DataRow("Admin")]
    public async Task EachAppRoleReachesTheInventoryPage(string role)
    {
        await using var factory = new WebHostFactory(useTestAuthentication: true, testRoles: [role]);
        using var client = factory.CreateHttpsClient();

        using var response = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("Guest")]
    [DataRow("requester")]
    public async Task ASignedInUserWithoutAnAppRoleIsSentToAccessDenied(string role)
    {
        string[] roles = role.Length == 0 ? [] : [role];
        await using var factory = new WebHostFactory(useTestAuthentication: true, testRoles: roles);
        using var client = factory.CreateHttpsClient();

        using var response = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual("/access-denied", response.Headers.Location!.AbsolutePath);
    }

    [TestMethod]
    public async Task ASignedInUserWithoutAnAppRoleCannotOpenTheInteractiveCircuit()
    {
        await using var factory = new WebHostFactory(useTestAuthentication: true, testRoles: []);
        using var client = factory.CreateHttpsClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/_blazor/negotiate?negotiateVersion=1", UriKind.Relative));

        using var response = await client.SendAsync(request, TestContext.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.CancellationToken);

        Assert.IsFalse(response.IsSuccessStatusCode, $"Negotiate answered {response.StatusCode}.");
        Assert.DoesNotContain("connectionToken", body);
    }

    [TestMethod]
    public async Task TheAccessDeniedPageLetsARolelessUserSignOut()
    {
        await using var factory = new WebHostFactory(useTestAuthentication: true, testRoles: []);
        using var client = factory.CreateHttpsClient();

        using var response = await client.GetAsync(new Uri("/access-denied", UriKind.Relative), TestContext.CancellationToken);
        var html = await response.Content.ReadAsStringAsync(TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Access denied", html);
        Assert.Contains("action=\"/authentication/sign-out\"", html);
    }
}
