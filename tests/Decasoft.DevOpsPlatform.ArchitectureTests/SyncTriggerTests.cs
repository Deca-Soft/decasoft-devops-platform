namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>The sync trigger checks no role: a page reaching it directly would let any user start a scan.</summary>
[TestClass]
public sealed class SyncTriggerTests
{
    [TestMethod]
    public void NoPageOrComponentUsesTheSyncTrigger()
    {
        var offenders = UiSources.Files()
            .Where(file => File.ReadAllText(file).Contains("IInventorySyncTrigger", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToArray();

        Assert.IsEmpty(offenders, $"Pages request a scan through InventoryScanRequests only; found in: {string.Join(", ", offenders)}.");
    }
}
