using System.Reflection;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// The Internal Agent API acts only for the person its verified ticket names (docs/23 §3): its endpoints sign the scope's
/// user in with a <c>TicketUser</c> and nothing else, and no other code signs one in.
/// </summary>
[TestClass]
public sealed class TicketUserTests
{
    private const string HostFolder = "hosts/Decasoft.DevOpsPlatform.Hosts.Web";
    private const string InternalAgentFolder = HostFolder + "/InternalAgent/";

    private static readonly Assembly Host = Assembly.Load("Decasoft.DevOpsPlatform.Hosts.Web");

    [TestMethod]
    public void TheInternalEndpointsSignInOnlyATicketUserAndNothingElseSignsOneIn()
    {
        var sources = HostSources();

        var turnSignIns = Calls(sources, "SignInForTurn").ToList();
        var cookieSignIns = Calls(sources, "SignIn").Where(call => call.File.StartsWith(InternalAgentFolder, StringComparison.Ordinal)).ToList();
        var sessionUsers = sources.Where(source => source.File.StartsWith(InternalAgentFolder, StringComparison.Ordinal) && source.Text.Contains("SignedInUser", StringComparison.Ordinal)).ToList();

        Assert.IsNotEmpty(turnSignIns, "The Internal Agent API no longer signs in a ticket user: the check no longer matches the sources.");
        Assert.IsEmpty(turnSignIns.Where(call => !call.File.StartsWith(InternalAgentFolder, StringComparison.Ordinal)).Select(call => call.File).ToList());
        Assert.IsEmpty(cookieSignIns.Select(call => call.File).ToList(), "The Internal Agent API signs in no session's user.");
        Assert.IsEmpty(sessionUsers.Select(source => source.File).ToList(), "The Internal Agent API reads no sign-in session.");
    }

    [TestMethod]
    public void ATicketUserIsTheOnlyUserATurnSignInTakes()
    {
        var operationUser = Host.GetType("Decasoft.DevOpsPlatform.Hosts.Web.OperationUser", throwOnError: true)!;
        var ticketUser = Host.GetType("Decasoft.DevOpsPlatform.Hosts.Web.InternalAgent.TicketUser", throwOnError: true)!;

        var turnSignIn = operationUser.GetMethod("SignInForTurn")!;

        Assert.AreEqual(ticketUser, Assert.ContainsSingle(turnSignIn.GetParameters()).ParameterType);
        Assert.IsTrue(typeof(ICurrentUser).IsAssignableFrom(ticketUser));
        Assert.IsTrue(ticketUser.IsSealed);
    }

    [TestMethod]
    public void TheHostDeclaresNoOtherCurrentUser()
    {
        var users = Host.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(ICurrentUser).IsAssignableFrom(type))
            .Select(type => type.Name)
            .Order(StringComparer.Ordinal);

        Assert.AreEqual("JobActor,NotSignedInUser,OperationUser,SignedInUser,TicketUser", string.Join(',', users));
    }

    private static IEnumerable<(string File, InvocationExpressionSyntax Call)> Calls(List<(string File, string Text)> sources, string name) =>
        sources.SelectMany(source => CSharpSyntaxTree.ParseText(source.Text).GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(call => call.Expression is MemberAccessExpressionSyntax member && member.Name.Identifier.ValueText == name)
            .Select(call => (source.File, call)));

    private static List<(string File, string Text)> HostSources()
    {
        var root = UiSources.RepositoryRoot();
        var separator = Path.DirectorySeparatorChar;
        return [.. Directory.EnumerateFiles(Path.Combine(root, HostFolder), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{separator}obj{separator}", StringComparison.Ordinal) && !path.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .Select(path => (Path.GetRelativePath(root, path).Replace('\\', '/'), File.ReadAllText(path)))];
    }
}
