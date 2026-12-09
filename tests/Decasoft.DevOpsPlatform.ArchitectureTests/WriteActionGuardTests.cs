using Decasoft.DevOpsPlatform.Application.Security;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// Over the syntax of the Application sources (the guard and the authorizer themselves excepted): a file that names a write
/// action (<c>AppAction.X</c>) demands it through IActionGuard.DemandAsync as the first statement of a method body, never
/// through IAuthorizer.Demand, and asks IAuthorizer.IsAllowed about it only in the methods listed below (to show a control).
/// An action held in a variable is not seen; RoleAuthorizer.Demand throws at run time for an allowed write either way.
/// </summary>
[TestClass]
public sealed class WriteActionGuardTests
{
    private static readonly HashSet<string> ExcludedFiles = new(StringComparer.Ordinal) { "EntraActionGuard.cs", "RoleAuthorizer.cs", "IAuthorizer.cs" };

    private static readonly HashSet<(string File, string Method)> IsAllowedForWrites =
    [
        ("InventoryScanRequests.cs", "GetAccessAsync"),
        ("InventoryRemovalApprovals.cs", "ListOpenAsync"),
        ("ChangeRequestApprovals.cs", "ListAwaitingDecisionAsync"),
        ("ChangeRequestApprovals.cs", "GetDecisionAccessAsync"),
        ("RequestPreviews.cs", "QueueRefusal"),
        ("ChangeRequestRuns.cs", "ListReadyToMarkAsync"),
        ("ChangeRequestRuns.cs", "MayMark"),
        ("AgentChat.cs", "MayChat"),
        ("ChangeRequestPlatformRuns.cs", "GetAccessAsync"),
    ];

    private static readonly HashSet<string> WriteActions = [.. Enum.GetValues<AppAction>().Where(AuthorizationTable.IsWrite).Select(action => action.ToString())];

    private static readonly string[] NoOffenders = [];

    [TestMethod]
    public void EveryWriteActionIsDemandedThroughTheGuardFirstAndNeverThroughTheAuthorizerAlone()
    {
        var sources = ApplicationSources();

        var offenders = sources.SelectMany(file => Offenders(file.Key, file.Value)).ToArray();
        var demanded = sources.Values.SelectMany(source => Calls(source, "DemandAsync")).Select(call => call.Action).ToHashSet(StringComparer.Ordinal);

        Assert.IsEmpty(offenders, $"Write actions: {string.Join("; ", offenders)}.");
        Assert.IsEmpty(WriteActions.Where(action => !demanded.Contains(action)).ToArray(), "A write action no service demands through the guard.");
    }

    [TestMethod]
    public void MarkingARequestAsRunIsAWriteTheRunsServiceDemandsThroughTheGuardFirst()
    {
        var runs = ApplicationSources()["ChangeRequestRuns.cs"];

        Assert.Contains(nameof(AppAction.MarkRequestRun), WriteActions);
        Assert.IsTrue(Calls(runs, "DemandAsync").Any(call => call.Action == nameof(AppAction.MarkRequestRun) && IsFirstStatement(call.Invocation)));
        Assert.IsEmpty(Offenders("ChangeRequestRuns.cs", runs).ToArray());
    }

    // DOP-43: the methods whose action needs a step-up verification (docs/12 "Sign-in and step-up verification").
    [TestMethod]
    [DataRow("ChangeRequestApprovals.cs", "ApproveAsync", nameof(AppAction.ApproveRequest))]
    [DataRow("ChangeRequestPlatformRuns.cs", "RunRequestAsync", nameof(AppAction.RunRequest))]
    [DataRow("PlatformSettings.cs", "ChangeAsync", nameof(AppAction.ChangePlatformSettings))]
    public void AnActionThatNeedsAStepUpDemandsItWithItsSubjectAsTheFirstStatement(string file, string method, string action)
    {
        var source = ApplicationSources()[file];

        Assert.IsTrue(
            Calls(source, "DemandAsync").Any(call => call.Action == action
                && EnclosingMember(call.Invocation) == method
                && call.Invocation.ArgumentList.Arguments.Count == 3
                && IsFirstStatement(call.Invocation)),
            $"{file} {method} demands {action} without a step-up subject, or not first.");
    }

    [TestMethod]
    public void TheApplicationSourcesAreFound() =>
        Assert.IsTrue(ApplicationSources().ContainsKey("InventoryScanRequests.cs"), "The Application sources were not found.");

    [TestMethod]
    [DataRow("public async Task RunAsync(CancellationToken ct) { await guard.DemandAsync(AppAction.RequestInventoryScan, ct).ConfigureAwait(false); trigger.RequestScan(); }")]
    [DataRow("public async Task RunAsync(CancellationToken ct)\n{\n    // await other.ReadAsync(ct);\n    await guard.DemandAsync(AppAction.RequestInventoryScan, ct);\n}")]
    [DataRow("private const string Url = \"https://graph.microsoft.com\"; public async Task RunAsync(CancellationToken ct) { await guard.DemandAsync(AppAction.RequestInventoryScan, ct); }")]
    [DataRow("public Task<bool> GetAccessAsync() => Task.FromResult(authorizer.IsAllowed(AppAction.RequestInventoryScan)); public async Task RunAsync(CancellationToken ct) { await guard.DemandAsync(AppAction.RequestInventoryScan, ct); }")]
    [DataRow("public async Task RunAsync(CancellationToken ct) { var roles = await guard.DemandAsync(AppAction.RequestInventoryScan, ct).ConfigureAwait(false); Use(roles); }")]
    public void TheCheckAcceptsTheGuardAsTheFirstStatement(string members) =>
        CollectionAssert.AreEqual(NoOffenders, Offenders("InventoryScanRequests.cs", InClass(members)).ToArray());

    [TestMethod]
    [DataRow("public async Task RunAsync(CancellationToken ct) { var refusal = await refusals.GetAsync(ct); await guard.DemandAsync(AppAction.RequestInventoryScan, ct); }", "not first")]
    [DataRow("public async Task RunAsync(CancellationToken ct) { var x = await repo.GetAsync(ct); if (x is not null) { await guard.DemandAsync(AppAction.RequestInventoryScan, ct); } }", "not first")]
    [DataRow("public async Task RunAsync(CancellationToken ct) { if (ct.CanBeCanceled) { await guard.DemandAsync(AppAction.RequestInventoryScan, ct); } }", "not first")]
    [DataRow("public async Task RunAsync(CancellationToken ct) { using (var scope = Open()) { await guard.DemandAsync(AppAction.RequestInventoryScan, ct); } }", "not first")]
    [DataRow("public async Task RunAsync(CancellationToken ct) { foreach (var id in ids) { await guard.DemandAsync(AppAction.RequestInventoryScan, ct); } }", "not first")]
    [DataRow("public async Task RunAsync(CancellationToken ct) { await unitOfWork.ExecuteInTransactionAsync(async t => await guard.DemandAsync(AppAction.RequestInventoryScan, t), ct); }", "not first")]
    [DataRow("public async Task RunAsync(CancellationToken ct) { var roles = Pick(await refusals.GetAsync(ct), await guard.DemandAsync(AppAction.RequestInventoryScan, ct)); }", "not first")]
    [DataRow("public Task RunAsync(CancellationToken ct) { authorizer.Demand(AppAction.RequestInventoryScan); return Task.CompletedTask; }", "IAuthorizer.Demand")]
    [DataRow("public bool CanAsync() => authorizer.IsAllowed(AppAction.RequestInventoryScan);", "IsAllowed in CanAsync")]
    [DataRow("public void Fire() => trigger.Fire(AppAction.RequestInventoryScan);", "without the guard")]
    [DataRow("public async Task RunAsync(CancellationToken ct) { await guard.DemandAsync(AppAction.ReadInventory, ct); trigger.Fire(AppAction.RequestInventoryScan); }", "without the guard")]
    public void TheCheckFindsEachWayAWriteSkipsOrDelaysTheGuard(string members, string expected)
    {
        var offenders = Offenders("Removals.cs", InClass(members)).ToArray();

        Assert.IsTrue(offenders.Any(offender => offender.Contains(expected, StringComparison.Ordinal)), $"Found: {string.Join("; ", offenders)}");
    }

    private static string InClass(string members) => $"public sealed class Probe {{ {members} }}";

    private static IEnumerable<string> Offenders(string file, string source)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        var named = root.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
            .Select(ActionName).OfType<string>().Where(WriteActions.Contains).ToHashSet(StringComparer.Ordinal);
        var guarded = Calls(root, "DemandAsync").ToList();

        foreach (var action in named.Where(action => !guarded.Any(call => call.Action == action)))
        {
            yield return $"{file}: {action} without the guard";
        }

        foreach (var call in guarded.Where(call => WriteActions.Contains(call.Action) && !IsFirstStatement(call.Invocation)))
        {
            yield return $"{file}: {call.Action} guard not first in {EnclosingMember(call.Invocation)}";
        }

        foreach (var call in Calls(root, "Demand").Where(call => WriteActions.Contains(call.Action)))
        {
            yield return $"{file}: {call.Action} through IAuthorizer.Demand";
        }

        foreach (var call in Calls(root, "IsAllowed").Where(call => WriteActions.Contains(call.Action)))
        {
            var member = EnclosingMember(call.Invocation);
            if (!IsAllowedForWrites.Contains((file, member)))
            {
                yield return $"{file}: {call.Action} IsAllowed in {member}";
            }
        }
    }

    private static IEnumerable<(string Action, InvocationExpressionSyntax Invocation)> Calls(string source, string method) =>
        Calls(CSharpSyntaxTree.ParseText(source).GetRoot(), method);

    private static IEnumerable<(string Action, InvocationExpressionSyntax Invocation)> Calls(SyntaxNode root, string method) =>
        root.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(invocation => invocation.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name } && name == method)
            .Select(invocation => (Action: invocation.ArgumentList.Arguments.FirstOrDefault()?.Expression is MemberAccessExpressionSyntax first ? ActionName(first) : null, invocation))
            .Where(call => call.Action is not null)
            .Select(call => (call.Action!, call.invocation));

    private static string? ActionName(MemberAccessExpressionSyntax access) =>
        access.Expression is IdentifierNameSyntax { Identifier.ValueText: "AppAction" } ? access.Name.Identifier.ValueText : null;

    // "await guard.DemandAsync(...)" or "await guard.DemandAsync(...).ConfigureAwait(false)" as the body's first statement, alone
    // or as the one value of a local, directly in the method (not in a lambda, a block or a local function).
    private static bool IsFirstStatement(InvocationExpressionSyntax call)
    {
        SyntaxNode awaited = call.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ConfigureAwait", Parent: InvocationExpressionSyntax configured }
            ? configured
            : call;
        StatementSyntax? statement = awaited.Parent switch
        {
            AwaitExpressionSyntax { Parent: ExpressionStatementSyntax alone } => alone,
            AwaitExpressionSyntax { Parent: EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Variables.Count: 1, Parent: LocalDeclarationStatementSyntax local } } } } => local,
            _ => null,
        };
        return statement is { Parent: BlockSyntax { Parent: MethodDeclarationSyntax } body }
            && body.Statements.FirstOrDefault() == statement;
    }

    private static string EnclosingMember(SyntaxNode node) =>
        node.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText
            ?? node.Ancestors().OfType<PropertyDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText
            ?? "(no member)";

    private static Dictionary<string, string> ApplicationSources()
    {
        var folder = Path.Combine(UiSources.RepositoryRoot(), "src", "Decasoft.DevOpsPlatform.Application");
        var separator = Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{separator}obj{separator}", StringComparison.Ordinal) && !file.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .Where(file => !ExcludedFiles.Contains(Path.GetFileName(file)))
            .ToDictionary(file => Path.GetFileName(file), File.ReadAllText, StringComparer.Ordinal);
    }
}
