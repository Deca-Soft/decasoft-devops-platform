using Decasoft.DevOpsPlatform.Application.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.AzureTests;

/// <summary>
/// The check before a write action against the real tenant: needs User.Read.All and Application.Read.All on the identity
/// the tests sign in with, DEVOPSAPP_TEST_ENTRA_SERVICE_PRINCIPAL_ID (the app's service principal object ID), DEVOPSAPP_TEST_ENTRA_APP_ID (its client ID) and
/// DEVOPSAPP_TEST_ENTRA_OBJECT_ID (an account assigned an app role on it).
/// </summary>
[TestClass]
[TestCategory("LocalOnly")]
[CICondition(ConditionMode.Exclude)]
public sealed class EntraDirectoryLiveTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task AnAssignedAccountIsFoundEnabledWithItsAppRoles()
    {
        LiveAzure.RequireEnabled();
        await using var services = LiveAzure.BuildServices();
        await using var scope = services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IEntraDirectory>();

        var account = await directory.FindAccountAsync(
            Guid.Parse(LiveAzure.Required("DEVOPSAPP_TEST_ENTRA_OBJECT_ID")),
            Application(),
            TestContext.CancellationToken);

        Assert.IsNotNull(account, "The account should exist in the tenant.");
        Assert.IsTrue(account.AccountEnabled);
        Assert.IsNotEmpty(account.AssignedRoles, "The account should hold at least one app role assigned to it directly.");
        Assert.IsTrue(account.AssignedRoles.All(AppRoles.All.Contains), "Every role value should be one of the platform's app roles.");
        TestContext.WriteLine($"Roles found: {string.Join(", ", account.AssignedRoles)}");
    }

    [TestMethod]
    public async Task AnAccountTheTenantDoesNotHaveIsNotFound()
    {
        LiveAzure.RequireEnabled();
        await using var services = LiveAzure.BuildServices();
        await using var scope = services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IEntraDirectory>();

        var account = await directory.FindAccountAsync(
            Guid.Parse("00000000-0000-0000-0000-00000000dead"),
            Application(),
            TestContext.CancellationToken);

        Assert.IsNull(account);
    }

    private static EntraApplication Application() => new(
        Guid.Parse(LiveAzure.Required("DEVOPSAPP_TEST_ENTRA_SERVICE_PRINCIPAL_ID")),
        Guid.Parse(LiveAzure.Required("DEVOPSAPP_TEST_ENTRA_APP_ID")));
}
