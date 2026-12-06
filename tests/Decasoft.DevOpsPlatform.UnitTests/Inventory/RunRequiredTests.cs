using System.Reflection;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

// A record written outside a run never counts as the latest run's, so production code must not be able to write one.
[TestClass]
public sealed class RunRequiredTests
{
    [TestMethod]
    public void EveryPublicWayToCreateAScanRecordTakesARunId()
    {
        var factories = typeof(InventoryScan).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.ReturnType == typeof(InventoryScan))
            .ToList();

        Assert.IsNotEmpty(factories);
        Assert.IsEmpty(factories.Where(m => !TakesRunId(m)).Select(Signature).ToList());
    }

    [TestMethod]
    public void EveryPublicSyncMethodThatWritesARecordTakesARunId()
    {
        var writers = typeof(InventorySync).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name is nameof(InventorySync.StartAsync) or nameof(InventorySync.RemoveUnconfiguredGroupsAsync))
            .ToList();

        Assert.HasCount(2, writers);
        Assert.IsEmpty(writers.Where(m => !TakesRunId(m)).Select(Signature).ToList());
    }

    [TestMethod]
    public void TheCoordinatorScansOnlyInsideARun()
    {
        var entries = typeof(InventorySyncCoordinator).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(m => m.Name)
            .ToList();

        CollectionAssert.AreEquivalent(new[] { nameof(InventorySyncCoordinator.RunAsync) }, entries);
    }

    private static bool TakesRunId(MethodInfo method) =>
        method.GetParameters().Any(p => p.Name == "inventoryRunId" && p.ParameterType == typeof(int));

    private static string Signature(MethodInfo method) =>
        $"{method.Name}({string.Join(", ", method.GetParameters().Select(p => $"{p.ParameterType.Name} {p.Name}"))})";
}
