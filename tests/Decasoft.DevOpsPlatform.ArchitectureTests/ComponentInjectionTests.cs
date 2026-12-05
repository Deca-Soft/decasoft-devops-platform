using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Operations;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// A service injected straight into a component runs outside the runner's per-operation scope, and
/// OperationAuthorizationTests never sees it; components reach services only through IOperationRunner.
/// </summary>
[TestClass]
public sealed partial class ComponentInjectionTests
{
    private static readonly string[] AllowedTypes =
    [
        typeof(IOperationRunner).FullName!,
        "Microsoft.AspNetCore.Components.NavigationManager",
        "Microsoft.Extensions.Logging.ILogger",
    ];

    [TestMethod]
    public void ComponentsInjectOnlyTheRunnerAndFrameworkServices()
    {
        var sources = UiSources.Files().Select(File.ReadAllText).ToList();

        var offenders = DisallowedInjections(sources);

        Assert.IsTrue(sources.Any(source => RazorInject().IsMatch(source)), "No @inject found: the check no longer matches the components.");
        Assert.IsEmpty(offenders, $"Components may inject only {string.Join(", ", AllowedTypes)}; found: {string.Join(", ", offenders)}.");
    }

    [TestMethod]
    public void TheCheckFindsApplicationServicesByShortOrQualifiedNameAndThroughTheInjectAttribute()
    {
        string[] sources =
        [
            "@inject InventoryQueries Queries",
            "@inject Decasoft.DevOpsPlatform.Application.Users.UserSessions Sessions",
            "@inject global::Decasoft.DevOpsPlatform.Application.Inventory.InventorySync Sync",
            "@inject Decasoft.DevOpsPlatform.Application.Fake.NavigationManager Lookalike",
            "[Inject] private InventoryScanRequests Requests { get; set; } = default!;",
            "[Microsoft.AspNetCore.Components.InjectAttribute]\n    public required IServiceProvider Services { get; init; }",
            "@inject IOperationRunner Runner",
            "@inject Decasoft.DevOpsPlatform.Application.Operations.IOperationRunner QualifiedRunner",
            "@inject ILogger<Inventory> Logger",
            "@inject ILogger<Dictionary<string, int>> NestedLogger",
            "@inject NavigationManager Navigation",
            "@inject Microsoft.AspNetCore.Components.NavigationManager QualifiedNavigation",
        ];

        string[] expected =
        [
            "InventoryQueries",
            "Decasoft.DevOpsPlatform.Application.Users.UserSessions",
            "Decasoft.DevOpsPlatform.Application.Inventory.InventorySync",
            "Decasoft.DevOpsPlatform.Application.Fake.NavigationManager",
            "InventoryScanRequests",
            "IServiceProvider",
        ];

        var offenders = DisallowedInjections(sources);

        CollectionAssert.AreEquivalent(expected, offenders.ToArray());
    }

    private static IReadOnlyList<string> DisallowedInjections(IEnumerable<string> sources) =>
        [.. sources
            .SelectMany(InjectedTypes)
            .Select(type => type.Replace("global::", string.Empty, StringComparison.Ordinal))
            .Where(type => !IsAllowed(type))
            .Distinct(StringComparer.Ordinal)];

    private static IEnumerable<string> InjectedTypes(string source)
    {
        foreach (Match match in RazorInject().Matches(source))
        {
            var declaration = match.Groups["declaration"].Value.Trim();
            var lastSpace = declaration.LastIndexOf(' ');
            yield return lastSpace > 0 ? declaration[..lastSpace].Trim() : declaration;
        }

        foreach (Match match in InjectAttribute().Matches(source))
        {
            yield return match.Groups["type"].Value.Trim();
        }
    }

    private static bool IsAllowed(string type)
    {
        var withoutTypeArguments = type.Split('<')[0].Trim();
        return withoutTypeArguments.Contains('.', StringComparison.Ordinal)
            ? AllowedTypes.Contains(withoutTypeArguments, StringComparer.Ordinal)
            : AllowedTypes.Any(allowed => allowed.EndsWith($".{withoutTypeArguments}", StringComparison.Ordinal));
    }

    [GeneratedRegex(@"@inject\s+(?<declaration>[^\r\n]+)")]
    private static partial Regex RazorInject();

    [GeneratedRegex(
        @"\[\s*(?:[\w.:]+\.)?Inject(?:Attribute)?\b[^\]]*\]\s*(?:(?:public|private|protected|internal|required|static|virtual|override|new)\s+)*(?<type>[^{;=]+?)\s+\w+\s*\{",
        RegexOptions.Singleline)]
    private static partial Regex InjectAttribute();
}
