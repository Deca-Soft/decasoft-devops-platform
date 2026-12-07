using System.Net;
using System.Text;
using Azure.Core;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Entra;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Azure;

[TestClass]
public sealed class GraphEntraPeopleSearchTests
{
    private const string AnaId = "0f6b2a9e-1c3d-4e5f-8a7b-9c0d1e2f3a4b";
    private static readonly string[] GraphScope = ["https://graph.microsoft.com/.default"];

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task ASearchAsksGraphForUsersByNameOrEmailWithEventualConsistency()
    {
        var graph = new FakeGraph(Ok(People(Person(AnaId, "Ana Torres", "ana@contoso.example", "ana@contoso.example"))));
        var credential = new FakeCredential();

        var people = await SearchAsync(graph, "ana", credential);

        var request = Assert.ContainsSingle(graph.Requests);
        Assert.AreEqual(HttpMethod.Get, request.Method, "Read-only: the platform never changes Entra ID.");
        Assert.AreEqual(
            """https://graph.microsoft.com/v1.0/users?$search="displayName:ana" OR "mail:ana"&$top=10&$select=id,displayName,mail,userPrincipalName""",
            Uri.UnescapeDataString(request.Uri.AbsoluteUri));
        Assert.AreEqual("eventual", request.ConsistencyLevel, "Graph refuses $search on users without it.");
        Assert.AreEqual("Bearer graph-token", request.Authorization);
        CollectionAssert.AreEqual(GraphScope, credential.Scopes.ToArray());
        Assert.AreEqual(new EntraPerson(Guid.Parse(AnaId), "Ana Torres", "ana@contoso.example", "ana@contoso.example"), Assert.ContainsSingle(people));
    }

    [TestMethod]
    public async Task AnAnswerWithMoreThanTenPeopleIsCutToTheFirstTen()
    {
        var everyone = Enumerable.Range(1, 12).Select(i => Person($"00000000-0000-0000-0000-{i:D12}", $"Person {i}", null, $"p{i}@contoso.example")).ToArray();
        var graph = new FakeGraph(Ok(People(everyone)));

        var people = await SearchAsync(graph, "person");

        Assert.HasCount(IEntraPeopleSearch.MaxResults, people);
        Assert.AreEqual("Person 10", people[^1].DisplayName);
    }

    [TestMethod]
    public async Task APersonWithoutNameOrMailIsKeptWithNulls()
    {
        var graph = new FakeGraph(Ok(People(Person(AnaId, null, null, null))));

        var person = Assert.ContainsSingle(await SearchAsync(graph, "ana"));

        Assert.AreEqual(new EntraPerson(Guid.Parse(AnaId), null, null, null), person);
    }

    // Graph's clause syntax: a double quote or a backslash inside the clause is escaped with a backslash; every other special
    // character is URL-encoded, so the term can't close its clause, add one, or start another query parameter.
    [TestMethod]
    [DataRow("an\"a", "an\\\"a")]
    [DataRow("an\\a", "an\\\\a")]
    [DataRow("x\" OR \"displayName:*", "x\\\" OR \\\"displayName:*")]
    [DataRow("a&$top=999#b", "a&$top=999#b")]
    [DataRow("ana+lu%20z", "ana+lu%20z")]
    public async Task TheTermStaysInsideItsClauses(string term, string escaped)
    {
        var graph = new FakeGraph(Ok(People()));

        await SearchAsync(graph, term);

        var uri = Assert.ContainsSingle(graph.Requests).Uri;
        var parameters = uri.Query.TrimStart('?').Split('&');
        Assert.HasCount(3, parameters, "Only $search, $top and $select.");
        Assert.IsTrue(string.IsNullOrEmpty(uri.Fragment));
        Assert.AreEqual($"$search=\"displayName:{escaped}\" OR \"mail:{escaped}\"", Uri.UnescapeDataString(parameters[0]));
        Assert.AreEqual("$top=10", parameters[1]);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.TooManyRequests)]
    [DataRow(HttpStatusCode.Forbidden)]
    [DataRow(HttpStatusCode.BadRequest)]
    [DataRow(HttpStatusCode.ServiceUnavailable)]
    public async Task AnErrorAnswerBecomesAFailureCarryingTheStatusOnly(HttpStatusCode status)
    {
        var graph = new FakeGraph(Status(status, """{"error":{"message":"Search for 'ana' by ana@contoso.example failed"}}"""));

        var error = await Assert.ThrowsExactlyAsync<EntraDirectoryException>(() => SearchAsync(graph, "ana"));

        Assert.AreEqual(EntraDirectoryFailure.ErrorStatus, error.Failure);
        Assert.AreEqual((int)status, error.StatusCode);
        Assert.DoesNotContain("contoso", error.ToString());
        Assert.DoesNotContain("ana", error.ToString());
    }

    [TestMethod]
    [DataRow("not json")]
    [DataRow("[]")]
    [DataRow("""{"value":{}}""")]
    [DataRow("""{"value":[42]}""")]
    [DataRow("""{"value":[{"displayName":"Ana"}]}""")]
    [DataRow("""{"value":[{"id":"not-a-guid","displayName":"Ana"}]}""")]
    [DataRow($$"""{"value":[{"id":"{{AnaId}}","displayName":7}]}""")]
    [DataRow($$"""{"value":[{"id":"{{AnaId}}","mail":true}]}""")]
    [DataRow($$"""{"value":[{"id":"{{AnaId}}","userPrincipalName":[]}]}""")]
    [DataRow("""{"value":[{"id":"00000000-0000-0000-0000-000000000000"}]}""")]
    public async Task AnAnswerMissingAFieldOrWithTheWrongKindIsDistrusted(string json)
    {
        var graph = new FakeGraph(Ok(json));

        var error = await Assert.ThrowsExactlyAsync<EntraDirectoryException>(() => SearchAsync(graph, "ana"));

        Assert.AreEqual(EntraDirectoryFailure.UnreadableAnswer, error.Failure);
    }

    [TestMethod]
    public async Task ATokenThatCannotBeIssuedIsNoAnswerAndNoCallIsMade()
    {
        var graph = new FakeGraph(Ok(People()));
        var credential = new FakeCredential { Failure = new InvalidOperationException("No token.") };

        var error = await Assert.ThrowsExactlyAsync<EntraDirectoryException>(() => SearchAsync(graph, "ana", credential));

        Assert.AreEqual(EntraDirectoryFailure.NoAnswer, error.Failure);
        Assert.IsEmpty(graph.Requests);
    }

    [TestMethod]
    [DataRow(typeof(HttpRequestException))]
    [DataRow(typeof(TimeoutException))]
    public async Task AnyFailureToGetAnAnswerIsNoAnswerWithItsTypeKept(Type failure)
    {
        var graph = new FakeGraph(_ => throw (Exception)Activator.CreateInstance(failure, "graph.microsoft.com unreachable")!);

        var error = await Assert.ThrowsExactlyAsync<EntraDirectoryException>(() => SearchAsync(graph, "ana"));

        Assert.AreEqual(EntraDirectoryFailure.NoAnswer, error.Failure);
        Assert.IsInstanceOfType(error.InnerException, failure);
    }

    // Someone is typing: a slow directory is given up on rather than holding the dialog for the resilience handler's 30 s.
    [TestMethod]
    [Timeout(10_000, CooperativeCancellation = true)]
    public async Task ADirectoryThatDoesNotAnswerInTimeIsNoAnswer()
    {
        var time = new FakeTimeProvider();
        var graph = new FakeGraph(Ok(People())) { Hang = true };
        var search = new GraphEntraPeopleSearch(Client(graph), new Lazy<TokenCredential>(new FakeCredential()), time)
            .SearchAsync("ana", TestContext.CancellationToken);

        await graph.Reached.Task.WaitAsync(TestContext.CancellationToken);
        time.Advance(GraphEntraPeopleSearch.Timeout - TimeSpan.FromMilliseconds(1));
        Assert.IsFalse(search.IsCompleted);
        time.Advance(TimeSpan.FromMilliseconds(1));

        var error = await Assert.ThrowsExactlyAsync<EntraDirectoryException>(() => search);
        Assert.AreEqual(EntraDirectoryFailure.NoAnswer, error.Failure);
    }

    [TestMethod]
    public async Task TheCallersCancellationIsNotAFailure()
    {
        using var cancel = new CancellationTokenSource();
        var graph = new FakeGraph(Ok(People())) { Hang = true };
        var search = new GraphEntraPeopleSearch(Client(graph), new Lazy<TokenCredential>(new FakeCredential()), new FakeTimeProvider())
            .SearchAsync("ana", cancel.Token);

        await graph.Reached.Task.WaitAsync(TestContext.CancellationToken);
        await cancel.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => search);
    }

    private Task<IReadOnlyList<EntraPerson>> SearchAsync(FakeGraph graph, string term, FakeCredential? credential = null) =>
        new GraphEntraPeopleSearch(Client(graph), new Lazy<TokenCredential>(credential ?? new FakeCredential()), new FakeTimeProvider())
            .SearchAsync(term, TestContext.CancellationToken);

    private static HttpClient Client(FakeGraph graph) => new(graph) { BaseAddress = GraphEntraDirectory.GraphRoot };

    private static string People(params string[] people) => $$"""{"value":[{{string.Join(",", people)}}]}""";

    private static string Person(string id, string? name, string? mail, string? principalName) =>
        $$"""{"id":"{{id}}","displayName":{{Json(name)}},"mail":{{Json(mail)}},"userPrincipalName":{{Json(principalName)}}}""";

    private static string Json(string? text) => text is null ? "null" : $"\"{text}\"";

    private static Func<HttpRequestMessage, HttpResponseMessage> Ok(string json) => Status(HttpStatusCode.OK, json);

    private static Func<HttpRequestMessage, HttpResponseMessage> Status(HttpStatusCode status, string json) => request =>
        new HttpResponseMessage(status) { RequestMessage = request, Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class FakeGraph(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(HttpMethod Method, Uri Uri, string? Authorization, string? ConsistencyLevel)> Requests { get; } = [];

        public bool Hang { get; init; }

        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Add((request.Method, uri, request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("ConsistencyLevel", out var values) ? string.Join(",", values) : null));
            Reached.TrySetResult();
            if (Hang)
            {
                await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancellationToken);
            }

            Assert.AreEqual("graph.microsoft.com", uri.Host);
            return answer(request);
        }
    }

    private sealed class FakeCredential : TokenCredential
    {
        public List<string> Scopes { get; } = [];

        public Exception? Failure { get; init; }

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The search asks for tokens asynchronously.");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Scopes.AddRange(requestContext.Scopes);
            return Failure is { } failure
                ? ValueTask.FromException<AccessToken>(failure)
                : ValueTask.FromResult(new AccessToken("graph-token", new DateTimeOffset(2100, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        }
    }
}
