using System.Net;
using System.Text;
using Azure.Core;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Entra;

namespace Decasoft.DevOpsPlatform.UnitTests.Azure;

[TestClass]
public sealed class GraphEntraDirectoryTests
{
    private const string ObjectId = "0f6b2a9e-1c3d-4e5f-8a7b-9c0d1e2f3a4b";
    private const string ServicePrincipalId = "5a1f0c3e-7b2d-4e8f-9a6c-1d2e3f4a5b6c";
    private const string AdminRoleId = "a0000000-0000-0000-0000-00000000000a";
    private const string ViewerRoleId = "b0000000-0000-0000-0000-00000000000b";
    private const string RetiredRoleId = "c0000000-0000-0000-0000-00000000000c";
    private const string UserPath = "/v1.0/users/" + ObjectId;
    private const string AssignmentsPath = "/v1.0/servicePrincipals/" + ServicePrincipalId + "/appRoleAssignedTo";
    private const string ServicePrincipalPath = "/v1.0/servicePrincipals/" + ServicePrincipalId;

    private const string RolesJson = $$"""
        {"appRoles":[
          {"id":"{{AdminRoleId}}","value":"Admin","isEnabled":true},
          {"id":"{{ViewerRoleId}}","value":"Viewer","isEnabled":true},
          {"id":"{{RetiredRoleId}}","value":"Approver","isEnabled":false}]}
        """;

    private static readonly string[] AdminOnly = ["Admin"];
    private static readonly string[] GraphScope = ["https://graph.microsoft.com/.default"];

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task AnEnabledAccountGetsTheValuesOfTheEnabledRolesAssignedToItself()
    {
        var graph = new FakeGraph
        {
            [UserPath] = Ok($$"""{"id":"{{ObjectId}}","accountEnabled":true}"""),
            [AssignmentsPath] = Ok($$"""
                {"value":[
                  {"appRoleId":"{{AdminRoleId}}","principalId":"{{ObjectId}}","principalType":"User"},
                  {"appRoleId":"{{ViewerRoleId}}","principalId":"d0000000-0000-0000-0000-00000000000d","principalType":"Group"},
                  {"appRoleId":"{{RetiredRoleId}}","principalId":"{{ObjectId}}","principalType":"User"},
                  {"appRoleId":"00000000-0000-0000-0000-000000000000","principalId":"{{ObjectId}}","principalType":"User"}]}
                """),
            [ServicePrincipalPath] = Ok(RolesJson),
        };

        var account = await Directory(graph).FindAccountAsync(Guid.Parse(ObjectId), Guid.Parse(ServicePrincipalId), TestContext.CancellationToken);

        Assert.IsNotNull(account);
        Assert.IsTrue(account.AccountEnabled);
        CollectionAssert.AreEqual(AdminOnly, account.AssignedRoles.ToArray(), "A group's role, a disabled role and default access grant nothing here.");
    }

    [TestMethod]
    public async Task EveryRequestCarriesTheGraphTokenAndAsksOnlyForWhatTheCheckNeeds()
    {
        var graph = new FakeGraph
        {
            [UserPath] = Ok($$"""{"id":"{{ObjectId}}","accountEnabled":true}"""),
            [AssignmentsPath] = Ok($$"""{"value":[{"appRoleId":"{{AdminRoleId}}","principalId":"{{ObjectId}}","principalType":"User"}]}"""),
            [ServicePrincipalPath] = Ok(RolesJson),
        };
        var credential = new FakeCredential();

        await Directory(graph, credential).FindAccountAsync(Guid.Parse(ObjectId), Guid.Parse(ServicePrincipalId), TestContext.CancellationToken);

        CollectionAssert.AreEqual(
            new[]
            {
                $"https://graph.microsoft.com/v1.0/users/{ObjectId}?$select=id,accountEnabled",
                $"https://graph.microsoft.com/v1.0/servicePrincipals/{ServicePrincipalId}/appRoleAssignedTo?$filter=principalId eq {ObjectId}&$select=appRoleId,principalId,principalType",
                $"https://graph.microsoft.com/v1.0/servicePrincipals/{ServicePrincipalId}?$select=appRoles",
            },
            graph.Requests.Select(r => Uri.UnescapeDataString(r.Uri.AbsoluteUri)).ToArray());
        Assert.IsTrue(graph.Requests.All(r => r.Method == HttpMethod.Get), "Read-only: the platform never changes Entra ID.");
        Assert.IsTrue(graph.Requests.All(r => r.Authorization == "Bearer graph-token"));
        CollectionAssert.AreEqual(GraphScope, credential.Scopes.ToArray());
    }

    [TestMethod]
    public async Task AnAccountGraphDoesNotKnowIsNullAndNothingMoreIsAsked()
    {
        var graph = new FakeGraph { [UserPath] = Status(HttpStatusCode.NotFound, """{"error":{"code":"Request_ResourceNotFound"}}""") };

        var account = await Directory(graph).FindAccountAsync(Guid.Parse(ObjectId), Guid.Parse(ServicePrincipalId), TestContext.CancellationToken);

        Assert.IsNull(account);
        Assert.ContainsSingle(graph.Requests);
    }

    [TestMethod]
    public async Task ADisabledAccountIsReportedWithoutAskingForItsRoles()
    {
        var graph = new FakeGraph { [UserPath] = Ok($$"""{"id":"{{ObjectId}}","accountEnabled":false}""") };

        var account = await Directory(graph).FindAccountAsync(Guid.Parse(ObjectId), Guid.Parse(ServicePrincipalId), TestContext.CancellationToken);

        Assert.IsNotNull(account);
        Assert.IsFalse(account.AccountEnabled);
        Assert.ContainsSingle(graph.Requests);
    }

    [TestMethod]
    public async Task AnAccountWithoutAssignmentsHasNoRolesAndTheRoleListIsNotRead()
    {
        var graph = new FakeGraph
        {
            [UserPath] = Ok($$"""{"id":"{{ObjectId}}","accountEnabled":true}"""),
            [AssignmentsPath] = Ok("""{"value":[]}"""),
        };

        var account = await Directory(graph).FindAccountAsync(Guid.Parse(ObjectId), Guid.Parse(ServicePrincipalId), TestContext.CancellationToken);

        Assert.IsNotNull(account);
        Assert.IsEmpty(account.AssignedRoles);
        Assert.HasCount(2, graph.Requests);
    }

    // An account Graph can't describe is not called disabled: a narrower permission would otherwise sign everyone out.
    [TestMethod]
    public async Task AnAnswerWithoutAccountEnabledIsAFailureNotADisabledAccount()
    {
        var graph = new FakeGraph { [UserPath] = Ok($$"""{"id":"{{ObjectId}}"}""") };

        await Assert.ThrowsExactlyAsync<EntraDirectoryException>(() =>
            Directory(graph).FindAccountAsync(Guid.Parse(ObjectId), Guid.Parse(ServicePrincipalId), TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task AssignmentPagesAreFollowedOnGraph()
    {
        var graph = new FakeGraph
        {
            [UserPath] = Ok($$"""{"id":"{{ObjectId}}","accountEnabled":true}"""),
            [AssignmentsPath] = Ok($$"""{"value":[],"@odata.nextLink":"https://graph.microsoft.com/v1.0/servicePrincipals/{{ServicePrincipalId}}/appRoleAssignedTo?$skiptoken=page2"}"""),
            [ServicePrincipalPath] = Ok(RolesJson),
        };
        graph.ByQuery["$skiptoken=page2"] = Ok($$"""{"value":[{"appRoleId":"{{AdminRoleId}}","principalId":"{{ObjectId}}","principalType":"User"}]}""");

        var account = await Directory(graph).FindAccountAsync(Guid.Parse(ObjectId), Guid.Parse(ServicePrincipalId), TestContext.CancellationToken);

        CollectionAssert.AreEqual(AdminOnly, account?.AssignedRoles.ToArray());
    }

    // The next link comes from the response; following it elsewhere would hand the Graph token to that host.
    [TestMethod]
    [DataRow("https://graph.example.invalid/v1.0/next")]
    [DataRow("http://graph.microsoft.com/v1.0/next")]
    [DataRow("https://graph.microsoft.com.example.invalid/v1.0/next")]
    public async Task ANextLinkOffGraphIsNeverFollowed(string nextLink)
    {
        var graph = new FakeGraph
        {
            [UserPath] = Ok($$"""{"id":"{{ObjectId}}","accountEnabled":true}"""),
            [AssignmentsPath] = Ok($$"""{"value":[],"@odata.nextLink":"{{nextLink}}"}"""),
        };

        await Assert.ThrowsExactlyAsync<EntraDirectoryException>(() =>
            Directory(graph).FindAccountAsync(Guid.Parse(ObjectId), Guid.Parse(ServicePrincipalId), TestContext.CancellationToken));

        Assert.HasCount(2, graph.Requests);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.TooManyRequests)]
    [DataRow(HttpStatusCode.Forbidden)]
    [DataRow(HttpStatusCode.ServiceUnavailable)]
    public async Task AnErrorAnswerBecomesAFailureCarryingTheStatusOnly(HttpStatusCode status)
    {
        var graph = new FakeGraph { [UserPath] = Status(status, """{"error":{"message":"ana@contoso.example is throttled"}}""") };

        var error = await Assert.ThrowsExactlyAsync<EntraDirectoryException>(() =>
            Directory(graph).FindAccountAsync(Guid.Parse(ObjectId), Guid.Parse(ServicePrincipalId), TestContext.CancellationToken));

        Assert.AreEqual((int)status, error.StatusCode);
        Assert.DoesNotContain("contoso", error.ToString());
    }

    [TestMethod]
    public async Task ATokenThatCannotBeIssuedIsAFailureWithoutAStatusAndNoCallIsMade()
    {
        var graph = new FakeGraph();
        var credential = new FakeCredential { Failure = new InvalidOperationException("No token for ana@contoso.example.") };

        var error = await Assert.ThrowsExactlyAsync<EntraDirectoryException>(() =>
            Directory(graph, credential).FindAccountAsync(Guid.Parse(ObjectId), Guid.Parse(ServicePrincipalId), TestContext.CancellationToken));

        Assert.IsNull(error.StatusCode);
        Assert.IsEmpty(graph.Requests);
    }

    [TestMethod]
    public async Task ANetworkFailureIsAFailureWithoutAStatus()
    {
        var graph = new FakeGraph { [UserPath] = _ => throw new HttpRequestException("graph.microsoft.com unreachable") };

        var error = await Assert.ThrowsExactlyAsync<EntraDirectoryException>(() =>
            Directory(graph).FindAccountAsync(Guid.Parse(ObjectId), Guid.Parse(ServicePrincipalId), TestContext.CancellationToken));

        Assert.IsNull(error.StatusCode);
    }

    private static GraphEntraDirectory Directory(FakeGraph graph, FakeCredential? credential = null) =>
        new(new HttpClient(graph) { BaseAddress = GraphEntraDirectory.GraphRoot }, new Lazy<TokenCredential>(credential ?? new FakeCredential()));

    private static Func<HttpRequestMessage, HttpResponseMessage> Ok(string json) => Status(HttpStatusCode.OK, json);

    private static Func<HttpRequestMessage, HttpResponseMessage> Status(HttpStatusCode status, string json) => request =>
        new HttpResponseMessage(status) { RequestMessage = request, Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class FakeGraph : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> _byPath = new(StringComparer.Ordinal);

        public Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> ByQuery { get; } = new(StringComparer.Ordinal);

        public List<(HttpMethod Method, Uri Uri, string? Authorization)> Requests { get; } = [];

        public Func<HttpRequestMessage, HttpResponseMessage> this[string path]
        {
            set => _byPath[path] = value;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Add((request.Method, uri, request.Headers.Authorization?.ToString()));
            var query = Uri.UnescapeDataString(uri.Query.TrimStart('?'));
            var answer = uri.Host == "graph.microsoft.com" && ByQuery.TryGetValue(query, out var byQuery) ? byQuery
                : uri.Host == "graph.microsoft.com" && _byPath.TryGetValue(uri.AbsolutePath, out var byPath) ? byPath
                : throw new InvalidOperationException($"The test serves nothing at {uri}.");
            return Task.FromResult(answer(request));
        }
    }

    private sealed class FakeCredential : TokenCredential
    {
        public List<string> Scopes { get; } = [];

        public Exception? Failure { get; init; }

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The directory asks for tokens asynchronously.");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Scopes.AddRange(requestContext.Scopes);
            return Failure is { } failure
                ? ValueTask.FromException<AccessToken>(failure)
                : ValueTask.FromResult(new AccessToken("graph-token", new DateTimeOffset(2100, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        }
    }
}
