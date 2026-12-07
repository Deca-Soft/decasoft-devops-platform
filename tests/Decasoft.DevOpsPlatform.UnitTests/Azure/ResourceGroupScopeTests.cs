using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.UnitTests.Azure;

[TestClass]
public sealed class ResourceGroupScopeTests
{
    private static readonly Guid Subscription = Guid.Parse("11111111-2222-3333-4444-555555555555");

    [TestMethod]
    [DataRow("rg-appsettings-test-a1b2c3")]
    [DataRow("My_Group.(prod)")]
    [DataRow("a")]
    [DataRow("grupo-señal")]
    public void AcceptsAzureResourceGroupNames(string name)
    {
        var scope = ResourceGroupScope.Create(Subscription, name);

        Assert.AreEqual(name, scope.ResourceGroupName);
        Assert.AreEqual(Subscription, scope.SubscriptionId);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("ends-with-period.")]
    [DataRow("has space")]
    [DataRow("quote'injection")]
    [DataRow("double\"quote")]
    [DataRow("pipe|where")]
    [DataRow("new\nline")]
    public void RejectsNamesThatAzureDoesNotAllow(string name)
    {
        var error = Assert.ThrowsExactly<DomainException>(() => ResourceGroupScope.Create(Subscription, name));

        Assert.AreEqual("scope.resource_group_invalid", error.Code);
        Assert.AreEqual(DomainErrorKind.Validation, error.Kind);
    }

    // A .NET "$" also matches before a final line break; the name goes into deployment scripts as a validated name.
    [TestMethod]
    [DataRow("rg-prod\n")]
    [DataRow("rg-prod\r\n")]
    public void ANameEndingInALineBreakIsRefused(string name)
    {
        var error = Assert.ThrowsExactly<DomainException>(() => ResourceGroupScope.Create(Subscription, name));

        Assert.AreEqual("scope.resource_group_invalid", error.Code);
    }

    [TestMethod]
    public void RejectsNamesLongerThan90Characters()
    {
        Assert.ThrowsExactly<DomainException>(() => ResourceGroupScope.Create(Subscription, new string('a', 91)));
        Assert.AreEqual(90, ResourceGroupScope.Create(Subscription, new string('a', 90)).ResourceGroupName.Length);
    }

    [TestMethod]
    public void RejectsAnEmptySubscription()
    {
        var error = Assert.ThrowsExactly<DomainException>(() => ResourceGroupScope.Create(Guid.Empty, "rg"));

        Assert.AreEqual("scope.subscription_required", error.Code);
    }
}
