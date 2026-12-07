using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Azure.Core;
using Decasoft.DevOpsPlatform.Application.Projects;
using Decasoft.DevOpsPlatform.Application.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.WebTests;

// What an Admin types is personal data: the real adapter, Program.cs's HttpClient pipeline (logging, resilience, OpenTelemetry)
// and every log category at Trace. Graph is a TLS server on loopback behind a real SocketsHttpHandler, so the runtime's own
// HTTP diagnostics (logs, events, the client activity) run as they do in Azure.
[TestClass]
public sealed class PeopleSearchLogTests
{
    private const string Term = "Qzxwerty";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    public async Task TheSearchTermIsInNoLogLineAndNoTraceTag()
    {
        var log = new LogRecorder();
        await using var graph = new LoopbackGraph();
        using var traces = new TraceRecorder();
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = new WebHostFactory(
            localEntra: entra,
            settings: new Dictionary<string, string>
            {
                ["Logging:LogLevel:Default"] = "Trace",
                ["Logging:LogLevel:Microsoft"] = "Trace",
                ["Logging:LogLevel:Microsoft.AspNetCore"] = "Trace",
                ["Logging:LogLevel:System"] = "Trace",
                ["Logging:LogLevel:System.Net.Http"] = "Trace",
                ["Logging:LogLevel:Polly"] = "Trace",
            },
            configureServices: services =>
            {
                services.AddSingleton<ILoggerProvider>(log);
                services.RemoveAll<TokenCredential>();
                services.AddSingleton<TokenCredential>(new FixedCredential());
                services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(graph.CreateHandler));
                services.ConfigureAll<HttpStandardResilienceOptions>(options => options.Retry.Delay = TimeSpan.FromMilliseconds(10));
            });
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        var people = await circuit.Runner.RunAsync<ProjectMemberSearch, IReadOnlyList<PersonDto>>((s, ct) => s.SearchPeopleAsync(Term, ct), TestContext.CancellationToken);

        Assert.AreEqual("Ana Qzxwerty", Assert.ContainsSingle(people).DisplayName);
        Assert.AreEqual(2, graph.Calls, "The 503 was retried: the resilience handler's lines are in the log too.");
        Assert.IsTrue(graph.Targets.All(target => Uri.UnescapeDataString(target).Contains(Term, StringComparison.Ordinal)), "The term did reach Graph, so its absence below means something.");
        Assert.IsTrue(log.Lines.Any(line => line.Category.StartsWith("System.Net.Http.HttpClient.IEntraPeopleSearch", StringComparison.Ordinal)), "HttpClient logged the request.");
        Assert.IsTrue(traces.Activities.Any(tags => tags.Any(tag => tag.Key == "url.full" && tag.Value.StartsWith("https://graph.microsoft.com/v1.0/users?", StringComparison.Ordinal))), "The call to Graph was traced.");
        Assert.IsEmpty(log.Lines.Where(line => line.Everything.Contains(Term, StringComparison.OrdinalIgnoreCase)).Select(line => $"{line.Category}: {line.Message}").ToList());
        Assert.IsEmpty(traces.Activities.SelectMany(tags => tags).Where(tag => tag.Value.Contains(Term, StringComparison.OrdinalIgnoreCase)).ToList());
    }

    private sealed class LoopbackGraph : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly X509Certificate2 _certificate = SelfSigned();
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _serving;
        private int _calls;

        public LoopbackGraph()
        {
            _listener.Start();
            _serving = ServeAsync();
        }

        public int Calls => Volatile.Read(ref _calls);

        public ConcurrentQueue<string> Targets { get; } = new();

        // Every connection, whatever host the request names, reaches this listener; only its certificate is trusted.
        public SocketsHttpHandler CreateHandler() => new()
        {
            ConnectCallback = async (_, cancellationToken) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                await socket.ConnectAsync((IPEndPoint)_listener.LocalEndpoint, cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            },
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate?.GetCertHashString() == _certificate.GetCertHashString(),
            },
        };

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();
            await _serving.ContinueWith(_ => { }, TaskScheduler.Default);
            _stop.Dispose();
            _certificate.Dispose();
        }

        private async Task ServeAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _ = AnswerAsync(client);
            }
        }

        private async Task AnswerAsync(TcpClient client)
        {
            using (client)
            {
                var tls = new SslStream(client.GetStream());
                await using (tls)
                {
                    await tls.AuthenticateAsServerAsync(_certificate, clientCertificateRequired: false, checkCertificateRevocation: false);
                    var head = new StringBuilder();
                    var buffer = new byte[4096];
                    while (!head.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                    {
                        var read = await tls.ReadAsync(buffer, _stop.Token);
                        if (read == 0)
                        {
                            return;
                        }

                        head.Append(Encoding.ASCII.GetString(buffer, 0, read));
                    }

                    Targets.Enqueue(head.ToString().Split(' ')[1]);
                    var (status, body) = Interlocked.Increment(ref _calls) == 1
                        ? ("503 Service Unavailable", $$$"""{"error":{"message":"No results for {{{Term}}}"}}""")
                        : ("200 OK", $$$"""{"value":[{"id":"0f6b2a9e-1c3d-4e5f-8a7b-9c0d1e2f3a4b","displayName":"Ana {{{Term}}}","mail":"ana@contoso.example","userPrincipalName":"ana@contoso.example"}]}""");
                    var content = Encoding.UTF8.GetBytes(body);
                    await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {content.Length}\r\nConnection: close\r\n\r\n"), _stop.Token);
                    await tls.WriteAsync(content, _stop.Token);
                }
            }
        }

        private static X509Certificate2 SelfSigned()
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=graph.microsoft.com", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            // SChannel serves TLS only with a key it can load from a PFX, not an ephemeral one.
            return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), password: null);
        }
    }

    // Listens to every source, as an exporter would: the HTTP client activity and anything OpenTelemetry adds to it.
    private sealed class TraceRecorder : IDisposable
    {
        private readonly ActivityListener _listener;

        public TraceRecorder()
        {
            _listener = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity => Activities.Enqueue(
                [
                    new("name", activity.DisplayName),
                    new("status", activity.StatusDescription ?? string.Empty),
                    .. activity.TagObjects.Select(tag => new KeyValuePair<string, string>(tag.Key, tag.Value?.ToString() ?? string.Empty)),
                ]),
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public ConcurrentQueue<KeyValuePair<string, string>[]> Activities { get; } = new();

        public void Dispose() => _listener.Dispose();
    }

    private sealed class FixedCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("graph-token", new DateTimeOffset(2100, 1, 1, 0, 0, 0, TimeSpan.Zero));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }
}
