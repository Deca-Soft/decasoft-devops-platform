using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Decasoft.DevOpsPlatform.Application.Inventory;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// A run end tells every open Inventory page of the process whether the scan it asked for ran: only the job may publish
/// one. Pages get <see cref="IInventoryRunEvents"/>, an object with no publish method; the UI must not name either type
/// that has one.
/// </summary>
[TestClass]
public sealed class RunEndPublishingTests
{
    private static readonly string[] PublishingTypes = [typeof(InventoryRunNotifier).FullName!, typeof(IInventoryRunPublisher).FullName!];

    [TestMethod]
    public void TheUiAssemblyReferencesNeitherTheNotifierNorThePublisher()
    {
        var offenders = ReferencedAmong(typeof(Web.UI.Pages.Inventory).Assembly);

        Assert.IsEmpty(offenders, $"Pages hear run ends through IInventoryRunEvents only; Web.UI references: {string.Join(", ", offenders)}.");
    }

    [TestMethod]
    public void NoPageOrComponentNamesTheNotifierOrThePublisher()
    {
        var offenders = UiSources.Files()
            .Where(file => File.ReadAllText(file) is var source
                && (source.Contains(nameof(InventoryRunNotifier), StringComparison.Ordinal) || source.Contains(nameof(IInventoryRunPublisher), StringComparison.Ordinal)))
            .Select(Path.GetFileName)
            .ToArray();

        Assert.IsEmpty(offenders, $"Pages hear run ends through IInventoryRunEvents only; found in: {string.Join(", ", offenders)}.");
    }

    // The host registers the notifier and the job takes the publisher, so its assembly references both.
    [TestMethod]
    public void TheCheckFindsBothTypesWhereTheHostUsesThem()
    {
        var found = ReferencedAmong(typeof(Hosts.Web.Components.Layout.MainLayout).Assembly);

        CollectionAssert.AreEquivalent(PublishingTypes, found.ToArray());
    }

    private static IReadOnlyList<string> ReferencedAmong(Assembly assembly)
    {
        using var stream = File.OpenRead(assembly.Location);
        using var image = new PEReader(stream);
        var metadata = image.GetMetadataReader();
        return [.. metadata.TypeReferences
            .Select(handle => metadata.GetTypeReference(handle))
            .Select(reference => $"{metadata.GetString(reference.Namespace)}.{metadata.GetString(reference.Name)}")
            .Where(PublishingTypes.Contains)
            .Distinct()];
    }
}
