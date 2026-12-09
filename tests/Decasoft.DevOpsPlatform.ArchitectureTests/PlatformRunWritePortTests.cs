using System.Reflection;
using Decasoft.DevOpsPlatform.Application.Azure.Executions;
using Decasoft.DevOpsPlatform.Application.Requests;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// DOP-170 done-when 6: nothing but a person pressing Run reaches the platform's Azure write port. Only the Run command checks the
/// identity's sign-in, only the job's step of a run that command queued sends a deployment, only that command queues one, no
/// production type takes the Run service, and only a page sends Run.
/// </summary>
[TestClass]
public sealed class PlatformRunWritePortTests
{
    private static readonly string[] SourceFolders = ["src", "hosts"];

    private static readonly string[] ProductionAssemblies =
    [
        "Decasoft.DevOpsPlatform.Domain",
        "Decasoft.DevOpsPlatform.Application",
        "Decasoft.DevOpsPlatform.Infrastructure.Persistence",
        "Decasoft.DevOpsPlatform.Infrastructure.Azure",
        "Decasoft.DevOpsPlatform.Web.UI",
        "Decasoft.DevOpsPlatform.Hosts.Web",
    ];

    [TestMethod]
    public void OnlyTheRunServiceAndTheJobsStepTakeTheDeploymentExecutor() =>
        CollectionAssert.AreEquivalent(new[] { nameof(ChangeRequestPlatformRuns), nameof(PlatformRunExecution) }, TypesTaking(typeof(IDeploymentExecutor)).ToArray());

    [TestMethod]
    public void OnlyTheStartOfRunQueuesAPlatformRun()
    {
        Assert.AreEqual("src/Decasoft.DevOpsPlatform.Application/Requests/PlatformRunQueuing.cs", Assert.ContainsSingle(SourcesContaining("PlatformRun.Queue(")));
        Assert.AreEqual("src/Decasoft.DevOpsPlatform.Application/Requests/PlatformRunRecorder.cs", Assert.ContainsSingle(SourcesContaining("queue.Add(")));
    }

    [TestMethod]
    public void NoProductionTypeTakesTheRunService() =>
        Assert.IsEmpty(TypesTaking(typeof(ChangeRequestPlatformRuns)).ToArray(), "A job, timer or service would queue a deployment without a person pressing Run.");

    [TestMethod]
    public void OnlyThePagesSendRun()
    {
        var senders = SourcesContaining($"RunAsync<{nameof(ChangeRequestPlatformRuns)}");

        Assert.IsNotEmpty(senders, "The page that sends Run was not found.");
        Assert.IsTrue(senders.All(file => file.StartsWith("src/Decasoft.DevOpsPlatform.Web.UI/", StringComparison.Ordinal)), $"Run is sent from: {string.Join(", ", senders)}.");
    }

    [TestMethod]
    public void TheCheckSeesATypeThatTakesTheExecutor() =>
        Assert.Contains(nameof(ChangeRequestPlatformRuns), TypesTaking(typeof(IDeploymentExecutor)).ToArray());

    private static string[] SourcesContaining(string text)
    {
        var root = UiSources.RepositoryRoot();
        return [.. SourceFolders
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*.*", SearchOption.AllDirectories))
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".razor", StringComparison.Ordinal))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(file => File.ReadAllText(file).Contains(text, StringComparison.Ordinal))
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))];
    }

    // A constructor parameter, or a field a primary constructor or a property keeps it in.
    private static IEnumerable<string> TypesTaking(Type port) =>
        ProductionAssemblies
            .Select(Assembly.Load)
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => !type.IsInterface && !port.IsAssignableFrom(type) && !IsWithin(type, port))
            .Where(type => type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                    .Any(constructor => constructor.GetParameters().Any(parameter => parameter.ParameterType == port))
                || type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static).Any(field => field.FieldType == port))
            .Select(type => type.Name)
            .Distinct(StringComparer.Ordinal);

    // The port's own async state machines keep it in a field.
    private static bool IsWithin(Type type, Type port) => type == port || (type.DeclaringType is { } outer && IsWithin(outer, port));
}
