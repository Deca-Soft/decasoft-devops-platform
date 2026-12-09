using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Security;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// The circuit runner resolves any registered service, so deny by default holds only if every service a page or
/// component runs checks the user's roles: job-only services (InventorySync, UserSessions, ...) take no authorizer.
/// </summary>
[TestClass]
public sealed partial class OperationAuthorizationTests
{
    [TestMethod]
    public void EveryServiceAPageOrComponentRunsTakesTheAuthorizer()
    {
        var sources = UiSources.Files().Select(File.ReadAllText).ToList();

        var offenders = ServicesWithoutAuthorizer(sources);

        Assert.IsTrue(sources.Any(source => NamedService().IsMatch(source)), "No RunAsync<T> call found: the check no longer matches the pages.");
        Assert.IsEmpty(offenders, $"Pages and components may run only services that take IAuthorizer; found: {string.Join(", ", offenders)}.");
    }

    [TestMethod]
    public void TheCheckFindsJobServicesAndCallsThatDoNotNameTheirService()
    {
        string[] sources =
        [
            "var scan = await Runner.RunAsync<InventorySync, int>((s, ct) => s.StartAsync(scope, ct), ct);",
            "await Runner.RunAsync<Decasoft.DevOpsPlatform.Application.Users.UserSessions>((s, ct) => s.RevokeAllAsync(7, ct), ct);",
            "var count = await Runner.RunAsync<InventoryQueries, int>((q, ct) => q.CountAsync(filter, ct), ct);",
            "await Runner.RunAsync((InventoryScanRequests s, CancellationToken ct) => s.RequestScanAsync(ct), ct);",
        ];

        var offenders = ServicesWithoutAuthorizer(sources);

        CollectionAssert.AreEquivalent(new[] { "InventorySync", "Decasoft.DevOpsPlatform.Application.Users.UserSessions", UnnamedService }, offenders.ToArray());
    }

    private const string UnnamedService = "RunAsync without a named service";

    // Closed list (docs/17 "Security patterns in code"): they take IAuthorizer for the internal API ticket's roles, and
    // ServiceRoleCheckTests leaves them out, so a page may never run them.
    private static readonly HashSet<string> JobOnlyServices = new(StringComparer.Ordinal) { "AgentToolRunner" };

    [TestMethod]
    public void APageRunningAJobOnlyServiceThatTakesTheAuthorizerIsFound()
    {
        var offenders = ServicesWithoutAuthorizer(["var answer = await Runner.RunAsync<AgentToolRunner, ToolCallAnswer>((r, ct) => r.StartAsync(call, ct), ct);"]);

        Assert.AreEqual("AgentToolRunner", Assert.ContainsSingle(offenders));
    }

    private static IReadOnlyList<string> ServicesWithoutAuthorizer(IEnumerable<string> sources)
    {
        var all = sources.ToList();
        var unnamed = all.Any(source => UnnamedCall().IsMatch(source)) ? [UnnamedService] : Array.Empty<string>();
        return [.. all
            .SelectMany(source => NamedService().Matches(source))
            .Select(match => match.Groups["type"].Value)
            .Distinct(StringComparer.Ordinal)
            .Where(name => !TakesTheAuthorizer(name))
            .Concat(unnamed)];
    }

    private static bool TakesTheAuthorizer(string typeName)
    {
        var simpleName = typeName[(typeName.LastIndexOf('.') + 1)..];
        if (JobOnlyServices.Contains(simpleName))
        {
            return false;
        }

        var type = typeof(IAuthorizer).Assembly.GetExportedTypes().SingleOrDefault(t => t.Name == simpleName);
        return type is { IsClass: true, IsAbstract: false }
            && type.GetConstructors() is { Length: > 0 } constructors
            && constructors.All(constructor => constructor.GetParameters().Any(parameter => parameter.ParameterType == typeof(IAuthorizer)));
    }

    [GeneratedRegex(@"\bRunAsync\s*<\s*(?<type>[A-Za-z_][\w.]*)")]
    private static partial Regex NamedService();

    [GeneratedRegex(@"\bRunAsync\s*\(")]
    private static partial Regex UnnamedCall();
}
