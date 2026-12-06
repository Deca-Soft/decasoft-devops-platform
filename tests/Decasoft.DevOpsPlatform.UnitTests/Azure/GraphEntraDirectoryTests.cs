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
    private const string OtherObjectId = "e0000000-0000-0000-0000-00000000000e";
    private const string ServicePrincipalId = "5a1f0c3e-7b2d-4e8f-9a6c-1d2e3f4a5b6c";
    private const string AppId = "66666666-7777-8888-9999-aaaaaaaaaaaa";
    private const string AdminRoleId = "a0000000-0000-0000-0000-00000000000a";
    private const string ViewerRoleId = "b0000000-0000-0000-0000-00000000000b";
    private const string RetiredRoleId = "c0000000-0000-0000-0000-00000000000c";
    private const string UserPath = "/v1.0/users/" + ObjectId;
    private const string AssignmentsPath = "/v1.0/servicePrincipals/" + ServicePrincipalId + "/appRoleAssignedTo";
    private const string ServicePrincipalPath = "/v1.0/servicePrincipals/" + ServicePrincipalId;

    private const string ServicePrincipalJson = $$"""
        {"appId":"{{AppId}}","appRoles":[
          {"id":"{{AdminRoleId}}","value":"Admin","isEnabled":true},
          {"id":"{{ViewerRoleId}}","value":"Viewer","isEnabled":true},
          {"id":"{{RetiredRoleId}}","value":"Approver","isEnabled":false}]}
        """;

    private const string EnabledUserJson = $$"""{"id":"{{ObjectId}}","accountEnabled":true}""";

    private const string AdminAssignmentJson = $$"""{"appRoleId":"{{AdminRoleId}}","principalId":"{{ObjectId}}","principalType":"User"}""";

    private static readonly EntraApplication Application = new(Guid.Parse(ServicePrincipalId), Guid.Parse(AppId));
    private static readonly string[] AdminOnly = ["Admin"];
    private static readonly string[] GraphScope = ["https://graph.microsoft.com/.default"];

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task AnEnabledAccountGetsTheValuesOfTheEnabledRolesAssignedToItself()
    {
        var graph = Answering(Assignments(
            AdminAssignmentJson,
            $$"""{"appRoleId":"{{ViewerRoleId}}","principalId":"d0000000-0000-0000-0000-00000000000d","principalType":"Group"}""",
            $$"""{"appRoleId":"{{ViewerRoleId}}","principalId":"{{OtherObjectId}}","principalType":"User"}""",
            $$"""{"appRoleId":"{{RetiredRoleId}}","principalId":"{{ObjectId}}","principalType":"User"}""",
            $$"""{"appRoleId":"00000000-0000-0000-0000-000000000000","principalId":"{{ObjectId}}","principalType":"User"}"""));

        var account = await FindAsync(graph);

        Assert.IsNotNull(account);
        Assert.IsTrue(account.AccountEnabled);
        CollectionAssert.AreEqual(AdminOnly, account.AssignedRoles.ToArray(), "Another person's or a group's role, a disabled role and default access grant nothing here.");
    }

    // Graph refuses $filter=principalId on appRoleAssignedTo (400 Request_UnsupportedQuery), so the list is read whole and matched here.
    [TestMethod]
    public async Task TheServicePrincipalIsReadFirstAndTheAssignmentsUnfiltered()
    {
        var graph = Answering(Assignments(AdminAssignmentJson));
        var credential = new FakeCredential();

        await FindAsync(graph, credential);

        CollectionAssert.AreEqual(
            new[]
            {
                $"https://graph.microsoft.com/v1.0/servicePrincipals/{ServicePrincipalId}?$select=appId,appRoles",
                $"https://graph.microsoft.com/v1.0/users/{ObjectId}?$select=id,accountEnabled",
                $"https://graph.microsoft.com/v1.0/servicePrincipals/{ServicePrincipalId}/appRoleAssignedTo?$select=principalId,principalType,appRoleId&$top=999",
            },
            graph.Requests.Select(r => Uri.UnescapeDataString(r.Uri.AbsoluteUri)).ToArray());
        Assert.IsTrue(graph.Requests.All(r => r.Method == HttpMethod.Get), "Read-only: the platform never changes Entra ID.");
        Assert.IsTrue(graph.Requests.All(r => r.Authorization == "Bearer graph-token"));
        CollectionAssert.AreEqual(GraphScope, credential.Scopes.ToArray());
    }

    // A service principal of the sign-in app proves the token reached the sign-in tenant; only then can a 404 mean "deleted".
    [TestMethod]
    public async Task AServicePrincipalOfAnotherAppIsDistrustedBeforeTheAccountIsAsked()
    {
        var graph = Answering(Assignments(AdminAssignmentJson));
        graph[ServicePrincipalPath] = Ok($$"""{"appId":"{{OtherObjectId}}","appRoles":[]}""");

        var error = await Assert.ThrowsExactlyAsync<EntraDirectoryException>(() => FindAsync(graph));

        Assert.AreEqual(EntraDirectoryFailure.OtherApplication, error.Failure);
        Assert.ContainsSingle(graph.Requests);
    }

    [TestMethod]
    public async Task AServicePrincipalGraphDoesNotKnowIsAFailureNotAMissingAccount()
    {
        var graph = Answering(Assignments(AdminAssignmentJson));
        graph[ServicePrincipalPath] = Status(HttpStatusCode.NotFound, """{"error":{"code":"Request_ResourceNotFound"}}""");

        var error = await Assert.ThrowsExactlyAsync<EntraDirectoryException>(() => FindAsync(graph));

        Assert.AreEqual(EntraDirectoryFailure.ErrorStatus, error.Failure);
        Assert.AreEqual(404, error.StatusCode);
        Assert.ContainsSingle(graph.Requests);
    }

    [TestMethod]
    public async Task AnAccountTheAppsTenantDoesNotHaveIsNullAndItsRolesAreNotAsked()
    {
        var graph = Answering(Assignments(AdminAssignmentJson));
        graph[UserPath] = Status(HttpStatusCode.NotFound, """{"error":{"code":"Request_ResourceNotFound"}}""");

        var account = await FindAsync(graph);

        Assert.IsNull(account);
        Assert.HasCount(2, graph.Requests);
    }

    [TestMethod]
    public async Task ADisabledAccountIsReportedWithoutAskingForItsRoles()
    {
        var graph = Answering(Assignments(AdminAssignmentJson));
        graph[UserPath] = Ok($$"""{"id":"{{ObjectId}}","accountEnabled":false}""");

        var account = await FindAsync(graph);

        Assert.IsNotNull(account);
        Assert.IsFalse(account.AccountEnabled);
        Assert.HasCount(2, graph.Requests);
    }

    [TestMethod]
    public async Task AnAccountWithoutAssignmentsHasNoRoles()
    {
        var account = await FindAsync(Answering(Assignments()));

        Assert.IsNotNull(account);
        Assert.IsEmpty(account.AssignedRoles);
    }

    [TestMethod]
    public async Task AssignmentPagesAreFollowedOnGraph()
    {
        var graph = Answering($$"""{"value":[],"@odata.nextLink":"https://graph.microsoft.com/v1.0/servicePrincipals/{{ServicePrincipalId}}/appRoleAssignedTo?$skiptoken=page2"}""");
        graph.ByQuery["$skiptoken=page2"] = Ok(Assignments(AdminAssignmentJson));

        var account = await FindAsync(graph);

        CollectionAssert.AreEqual(AdminOnly, account?.AssignedRoles.ToArray());
    }

    // Not reaching the end could miss the account's assignment: a negative from a partial list would sign someone out wrongly.
    [TestMethod]
    public async Task MoreAssignmentPagesThanTheCapAreAFailureNotAMissingRole()
    {
        var graph = Answering($$"""{"value":[],"@odata.nextLink":"https://graph.microsoft.com/v1.0/servicePrincipals/{{ServicePrincipalId}}/appRoleAssignedTo?$skiptoken=again"}""");
        graph.ByQuery["$skiptoken=again"] = Ok($$"""{"value":[],"@odata.nextLink":"https://graph.microsoft.com/v1.0/servicePrincipals/{{ServicePrincipalId}}/appRoleAssignedTo?$skiptoken=again"}""");

        var error = await Assert.ThrowsExactlyAsync<EntraDirectoryException>(() => FindAsync(graph));

        Assert.AreEqual(EntraDirectoryFailure.TooManyAssignments, error.Failure);
        Assert.HasCount(2 + GraphEntraDirectory.MaxAssignmentPages, graph.Requests);
    }

    // The next link comes from the response; following it elsewhere would hand the Graph token to that host.
    [TestMethod]
    [DataRow("https://graph.example.invalid/v1.0/next")]
    [DataRow("http://graph.microsoft.com/v1.0/next")]
    [DataRow("https://graph.microsoft.com.example.invalid/v1.0/next")]
    [DataRow("https://graph.microsoft.com:8443/v1.0/next")]
    public async Task ANextLinkOffGraphIsNeverFollowed(string nextLink)
    {
        var graph = Answering($$"""{"value":[],"@odata.nextLink":"{{nextLink}}"}""");

        var error = await Assert.ThrowsExactlyAsync<EntraDirectoryException>(() => FindAsync(graph));

        Assert.AreEqual(EntraDirectoryFailure.UnreadableAnswer, error.Failure);
        Assert.HasCount(3, graph.Requests);
    }

    // Each of these, read leniently, would drop an assignment and end someone's sessions; the whole answer is distrusted instead.
    [TestMethod]
    [DataRow("users", $$"""{"id":"{{ObjectId}}"}""")]
    [DataRow("users", $$"""{"id":"{{ObjectId}}","accountEnabled":"true"}""")]
    [DataRow("users", "[]")]
    [DataRow("servicePrincipal", """{"appRoles":[]}""")]
    [DataRow("servicePrincipal", """{"appId":42,"appRoles":[]}""")]
    [DataRow("servicePrincipal", $$"""{"appId":"{{AppId}}"}""")]
    [DataRow("servicePrincipal", $$"""{"appId":"{{AppId}}","appRoles":[{"value":"Admin","isEnabled":true}]}""")]
    [DataRow("servicePrincipal", $$"""{"appId":"{{AppId}}","appRoles":[{"id":"{{AdminRoleId}}","value":"Admin"}]}""")]
    [DataRow("servicePrincipal", $$"""{"appId":"{{AppId}}","appRoles":[{"id":"{{AdminRoleId}}","value":"Admin","isEnabled":"yes"}]}""")]
    [DataRow("servicePrincipal", $$"""{"appId":"{{AppId}}","appRoles":[{"id":"{{AdminRoleId}}","isEnabled":true}]}""")]
    [DataRow("servicePrincipal", $$"""{"appId":"{{AppId}}","appRoles":[{"id":"{{AdminRoleId}}","value":7,"isEnabled":true}]}""")]
    [DataRow("servicePrincipal", $$"""{"appId":"{{AppId}}","appRoles":["{{AdminRoleId}}"]}""")]
    [DataRow("assignments", """{"value":{}}""")]
    [DataRow("assignments", """{"value":[42]}""")]
    [DataRow("assignments", $$"""{"value":[{"appRoleId":"{{AdminRoleId}}","principalType":"User"}]}""")]
    [DataRow("assignments", $$"""{"value":[{"appRoleId":"{{AdminRoleId}}","principalId":42,"principalType":"User"}]}""")]
    [DataRow("assignments", $$"""{"value":[{"appRoleId":"{{AdminRoleId}}","principalId":"{{ObjectId}}"}]}""")]
    [DataRow("assignments", $$"""{"value":[{"appRoleId":"{{AdminRoleId}}","principalId":"{{ObjectId}}","principalType":1}]}""")]
    [DataRow("assignments", $$"""{"value":[{"principalId":"{{ObjectId}}","principalType":"User"}]}""")]
    [DataRow("assignments", $$"""{"value":[{"appRoleId":"admin","principalId":"{{ObjectId}}","principalType":"User"}]}""")]
    [DataRow("assignments", """{"value":[],"@odata.nextLink":7}""")]
    [DataRow("assignments", "not json")]
    public async Task AnAnswerMissingAFieldOrWithTheWrongKindIsDistrusted(string which, string json)
    {
        var graph = Answering(Assignments(AdminAssignmentJson));
        graph[which switch { "users" => UserPath, "servicePrincipal" => ServicePrincipalPath, _ => AssignmentsPath }] = Ok(json);

        var error = await Assert.ThrowsExactlyAsync<EntraDirectoryException>(() => FindAsync(graph));

        Assert.AreEqual(EntraDirectoryFailure.UnreadableAnswer, error.Failure);
    }

    // A role whose value is null can't be in a token's roles claim, so it grants nothing; it isn't a reason to distrust the answer.
    [TestMethod]
    public async Task ARoleWhoseValueIsNullGrantsNothing()
    {
        var graph = Answering(Assignments(AdminAssignmentJson));
        graph[ServicePrincipalPath] = Ok($$"""{"appId":"{{AppId}}","appRoles":[{"id":"{{AdminRoleId}}","value":null,"isEnabled":true}]}""");

        var account = await FindAsync(graph);

        Assert.IsNotNull(account);
        Assert.IsEmpty(account.AssignedRoles);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.TooManyRequests)]
    [DataRow(HttpStatusCode.Forbidden)]
    [DataRow(HttpStatusCode.ServiceUnavailable)]
    public async Task AnErrorAnswerBecomesAFailureCarryingTheStatusOnly(HttpStatusCode status)
    {
        var graph = Answering(Assignments(AdminAssignmentJson));
        graph[UserPath] = Status(status, """{"error":{"message":"ana@contoso.example is throttled"}}""");

        var error = await Assert.ThrowsExactlyAsync<EntraDirectoryException>(() => FindAsync(graph));

        Assert.AreEqual(EntraDirectoryFailure.ErrorStatus, error.Failure);
        Assert.AreEqual((int)status, error.StatusCode);
        Assert.DoesNotContain("contoso", error.ToString());
    }

    [TestMethod]
    public async Task ATokenThatCannotBeIssuedIsNoAnswerAndNoCallIsMade()
    {
        var graph = Answering(Assignments(AdminAssignmentJson));
        var credential = new FakeCredential { Failure = new InvalidOperationException("No token for ana@contoso.example.") };

        var error = await Assert.ThrowsExactlyAsync<EntraDirectoryException>(() => FindAsync(graph, credential));

        Assert.AreEqual(EntraDirectoryFailure.NoAnswer, error.Failure);
        Assert.IsNull(error.StatusCode);
        Assert.IsInstanceOfType<InvalidOperationException>(error.InnerException);
        Assert.IsEmpty(graph.Requests);
    }

    // The resilience handler's timeout and circuit breaker throw their own types; any failure to get an answer is NoAnswer.
    [TestMethod]
    [DataRow(typeof(HttpRequestException))]
    [DataRow(typeof(TimeoutException))]
    [DataRow(typeof(InvalidOperationException))]
    public async Task AnyFailureToGetAnAnswerIsNoAnswerWithItsTypeKept(Type failure)
    {
        var graph = Answering(Assignments(AdminAssignmentJson));
        graph[UserPath] = _ => throw (Exception)Activator.CreateInstance(failure, "graph.microsoft.com unreachable")!;

        var error = await Assert.ThrowsExactlyAsync<EntraDirectoryException>(() => FindAsync(graph));

        Assert.AreEqual(EntraDirectoryFailure.NoAnswer, error.Failure);
        Assert.IsNull(error.StatusCode);
        Assert.IsInstanceOfType(error.InnerException, failure);
    }

    private Task<EntraAccount?> FindAsync(FakeGraph graph, FakeCredential? credential = null) =>
        new GraphEntraDirectory(new HttpClient(graph) { BaseAddress = GraphEntraDirectory.GraphRoot }, new Lazy<TokenCredential>(credential ?? new FakeCredential()))
            .FindAccountAsync(Guid.Parse(ObjectId), Application, TestContext.CancellationToken);

    private static FakeGraph Answering(string assignmentsJson) => new()
    {
        [ServicePrincipalPath] = Ok(ServicePrincipalJson),
        [UserPath] = Ok(EnabledUserJson),
        [AssignmentsPath] = Ok(assignmentsJson),
    };

    private static string Assignments(params string[] assignments) => $$"""{"value":[{{string.Join(",", assignments)}}]}""";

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
                : throw new AssertFailedException($"The test serves nothing at {uri}.");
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
