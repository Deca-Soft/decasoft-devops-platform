using System.Text;
using Decasoft.DevOpsPlatform.Application.Conversations.Agent;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;
using Decasoft.DevOpsPlatform.Hosts.Agents;
using Decasoft.DevOpsPlatform.Infrastructure.Claude;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using System.Text.Json.Nodes;

namespace Decasoft.DevOpsPlatform.UnitTests.Agents;

/// <summary>The Agents host's loopback MCP endpoint (docs/23 §8.2): only the CLI of an open turn, with its bearer token, gets in.</summary>
[TestClass]
public sealed class McpEndpointTests
{
    private const string ToolsList = """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task ARequestWithAnOriginHeaderIsForbiddenEvenWithTheRightToken()
    {
        var (sessions, token, registration) = OpenSession();
        using (registration)
        {
            var http = Request(ToolsList, $"Bearer {token}");
            http.Request.Headers.Origin = "http://localhost:3000";

            Assert.AreEqual(StatusCodes.Status403Forbidden, StatusOf(await HandleAsync(http, sessions)));
        }
    }

    [TestMethod]
    [DataRow(null, DisplayName = "No Authorization header")]
    [DataRow("Bearer 0000", DisplayName = "A token of no open session")]
    [DataRow("Basic dXNlcjpwYXNz", DisplayName = "Another scheme")]
    public async Task ARequestWithoutTheSessionsBearerTokenIsUnauthorized(string? authorization)
    {
        var (sessions, _, registration) = OpenSession();
        using (registration)
        {
            Assert.AreEqual(StatusCodes.Status401Unauthorized, StatusOf(await HandleAsync(Request(ToolsList, authorization), sessions)));
        }
    }

    [TestMethod]
    public async Task ATokenStopsWorkingOnceItsTurnEnded()
    {
        var (sessions, token, registration) = OpenSession();
        registration.Dispose();

        Assert.AreEqual(StatusCodes.Status401Unauthorized, StatusOf(await HandleAsync(Request(ToolsList, $"Bearer {token}"), sessions)));
    }

    [TestMethod]
    [DataRow(true, DisplayName = "Declared length")]
    [DataRow(false, DisplayName = "Chunked, no declared length")]
    public async Task ABodyOverTheLimitIsRefusedWithoutBeingHandled(bool declared)
    {
        var (sessions, token, registration) = OpenSession();
        using (registration)
        {
            var body = """{"jsonrpc":"2.0","id":1,"method":"tools/list","padding":""" + "\"" + new string('x', McpServer.MaxRequestBytes) + "\"}";
            var http = Request(body, $"Bearer {token}");
            http.Request.ContentLength = declared ? Encoding.UTF8.GetByteCount(body) : null;

            Assert.AreEqual(StatusCodes.Status413PayloadTooLarge, StatusOf(await HandleAsync(http, sessions)));
        }
    }

    [TestMethod]
    public async Task TheSessionsCliIsAnswered()
    {
        var (sessions, token, registration) = OpenSession();
        using (registration)
        {
            var result = await HandleAsync(Request(ToolsList, $"Bearer {token}"), sessions);

            Assert.IsInstanceOfType<ContentHttpResult>(result);
            Assert.Contains("projects_list_mine_v1", ((ContentHttpResult)result).ResponseContent!);
        }
    }

    private static Task<IResult> HandleAsync(HttpContext http, McpSessions sessions) =>
        McpEndpoint.HandleAsync(http, sessions, new McpServer(new AgentToolCatalog(AgentToolServices.Catalog).Definitions));

    private static (McpSessions Sessions, string Token, IDisposable Registration) OpenSession()
    {
        var sessions = new McpSessions();
        var token = McpSessions.NewToken();
        return (sessions, token, sessions.Open(token, new NoTools()));
    }

    private DefaultHttpContext Request(string body, string? authorization)
    {
        var http = new DefaultHttpContext { RequestAborted = TestContext.CancellationToken };
        http.Request.Method = HttpMethods.Post;
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        if (authorization is not null)
        {
            http.Request.Headers.Authorization = authorization;
        }

        return http;
    }

    private static int? StatusOf(IResult result) => (result as IStatusCodeHttpResult)?.StatusCode;

    private sealed class NoTools : IMcpToolSession
    {
        public Task<ToolOutcome> CallAsync(string name, JsonNode? arguments, CancellationToken cancellationToken) =>
            Task.FromResult(new ToolOutcome("{}", IsError: false));
    }
}
