using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.ArchitectureTests.Probes;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// A request event makes every open request page of the process read its request again: only the request services and the
/// preview job may publish one. Pages get <see cref="IRequestEvents"/>, an object with no publish method; the UI must not name
/// either type that has one.
/// </summary>
[TestClass]
public sealed class RequestEventPublishingTests
{
    private static readonly string[] PublishingTypes = [typeof(RequestEventNotifier).FullName!, typeof(IRequestEventPublisher).FullName!];

    [TestMethod]
    public void TheUiAssemblyReferencesNeitherTheNotifierNorThePublisher()
    {
        var offenders = ReferencedAmong(typeof(Web.UI.Requests.RequestDetail).Assembly);

        Assert.IsEmpty(offenders, $"Pages hear request events through IRequestEvents only; Web.UI references: {string.Join(", ", offenders)}.");
    }

    [TestMethod]
    public void NoPageOrComponentNamesTheNotifierOrThePublisher()
    {
        var offenders = UiSources.Files()
            .Where(file => File.ReadAllText(file) is var source
                && (source.Contains(nameof(RequestEventNotifier), StringComparison.Ordinal) || source.Contains(nameof(IRequestEventPublisher), StringComparison.Ordinal)))
            .Select(Path.GetFileName)
            .ToArray();

        Assert.IsEmpty(offenders, $"Pages hear request events through IRequestEvents only; found in: {string.Join(", ", offenders)}.");
    }

    // The Application assembly defines both types, so it has no reference to them; this assembly's probe names both.
    [TestMethod]
    public void TheCheckFindsBothTypesWhereAComponentNamesThem()
    {
        var found = ReferencedAmong(typeof(RequestNotifierProbe).Assembly);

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
