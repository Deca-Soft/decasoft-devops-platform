using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;

namespace Decasoft.DevOpsPlatform.UnitTests.Deployments;

[TestClass]
public sealed class StackSettingsTests
{
    private static readonly Guid First = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Second = Guid.Parse("22222222-2222-2222-2222-222222222222");

    // docs/06: a resource the template no longer has is left alone, and nothing blocks portal changes yet.
    [TestMethod]
    public void TheDefaultDetachesAndDeniesNothing()
    {
        var settings = StackSettings.Default;

        Assert.AreEqual(ActionOnUnmanage.DetachAll, settings.ActionOnUnmanage);
        Assert.AreEqual(DenySettingsMode.None, settings.DenySettingsMode);
        Assert.IsFalse(settings.ApplyToChildScopes);
        Assert.IsEmpty(settings.ExcludedPrincipals);
    }

    // The bundle hash covers the list, so the same principals in another order must be the same settings.
    [TestMethod]
    public void ExcludedPrincipalsAreKeptInOneOrder()
    {
        var settings = new StackSettings(ActionOnUnmanage.DetachAll, DenySettingsMode.DenyWriteAndDelete, applyToChildScopes: true, [Second, First]);

        CollectionAssert.AreEqual(new List<Guid> { First, Second }, settings.ExcludedPrincipals.ToList());
        Assert.IsTrue(settings.ApplyToChildScopes);
    }

    [TestMethod]
    public void UnknownModesEmptyOrRepeatedPrincipalsAndTooManyPrincipalsAreRefused()
    {
        var six = Enumerable.Range(1, StackSettings.ExcludedPrincipalsMaxCount + 1).Select(index => new Guid(index, 0, 0, new byte[8])).ToList();

        Refused(() => new StackSettings((ActionOnUnmanage)0, DenySettingsMode.None));
        Refused(() => new StackSettings(ActionOnUnmanage.DetachAll, (DenySettingsMode)9));
        Refused(() => new StackSettings(ActionOnUnmanage.DetachAll, DenySettingsMode.DenyDelete, excludedPrincipals: [Guid.Empty]));
        Refused(() => new StackSettings(ActionOnUnmanage.DetachAll, DenySettingsMode.DenyDelete, excludedPrincipals: [First, First]));
        Refused(() => new StackSettings(ActionOnUnmanage.DetachAll, DenySettingsMode.DenyDelete, excludedPrincipals: six));
    }

    // With no deny settings there is nothing to exclude anyone from or apply to child scopes.
    [TestMethod]
    public void ExclusionsAndChildScopesNeedADenyMode()
    {
        Refused(() => new StackSettings(ActionOnUnmanage.DetachAll, DenySettingsMode.None, applyToChildScopes: true));
        Refused(() => new StackSettings(ActionOnUnmanage.DetachAll, DenySettingsMode.None, excludedPrincipals: [First]));
    }

    private static void Refused(Func<StackSettings> create)
    {
        var error = Assert.ThrowsExactly<DomainException>(() => create());

        Assert.AreEqual(DeploymentErrorCodes.StackSettingsInvalid, error.Code);
    }
}
