using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Web.UI.Pages;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed partial class LogCanaryTests
{
    private const string Prefix = "Decasoft.DevOpsPlatform.";
    private static readonly string[] SourceFolders = ["src", "hosts"];

    private static readonly HashSet<Type> KnownValueTypes =
    [
        typeof(bool), typeof(byte), typeof(short), typeof(int), typeof(long), typeof(float), typeof(double), typeof(decimal),
        typeof(DateTime), typeof(DateTimeOffset), typeof(TimeSpan), typeof(Guid),
    ];

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void TheCheckReachesEveryLoggerMessageInTheSolution()
    {
        var declared = DeclaredLoggerMessages();

        var found = LoggerMessages().Select(Name).Order(StringComparer.Ordinal).ToList();

        Assert.IsNotEmpty(declared, "The source scan found no [LoggerMessage], so the comparison proves nothing.");
        var unreached = declared.Except(found).ToList();
        var unread = found.Except(declared).ToList();
        Assert.IsEmpty(unreached, "Declared in src/ or hosts/ but not reachable from the Web host's assemblies: " + string.Join(", ", unreached));
        Assert.IsEmpty(unread, "Reached by reflection but missed by the source scan: " + string.Join(", ", unread));
        Assert.HasCount(declared.Count, found);
        Assert.IsEmpty(LoggerMessages().Where(method => !method.IsStatic).Select(Name).ToList(), "The check invokes static [LoggerMessage] methods only.");
    }

    [TestMethod]
    public void EveryLoggerMessageParameterIsOfATypeTheCheckKnows()
    {
        var unknown = LoggerMessages()
            .SelectMany(method => method.GetParameters().Select(parameter => (method, parameter)))
            .Where(pair => !IsKnown(pair.parameter.ParameterType))
            .Select(pair => $"{Name(pair.method)}({pair.parameter.ParameterType.Name} {pair.parameter.Name})")
            .ToList();

        Assert.IsEmpty(unknown, "Teach the check what these carry before logging them: " + string.Join(", ", unknown));
    }

    [TestMethod]
    public void TheCanaryHandedToAnyLoggerMessageFailsTheCheck()
    {
        var canary = new LogCanary();
        var missed = new List<string>();

        foreach (var method in LoggerMessages())
        {
            var parameters = method.GetParameters();
            for (var index = 0; index < parameters.Length; index++)
            {
                if (!CarriesText(parameters[index].ParameterType))
                {
                    continue;
                }

                foreach (var form in canary.Forms)
                {
                    var log = new LogRecorder();
                    method.Invoke(null, Arguments(parameters, log.CreateLogger(method.DeclaringType!.FullName!), index, form));

                    if (canary.Find(log.Lines).Count == 0)
                    {
                        missed.Add($"{Name(method)}({parameters[index].Name})");
                    }
                }
            }
        }

        Assert.IsEmpty(missed, "The canary went through these without the check seeing it: " + string.Join(", ", missed));
    }

    [TestMethod]
    public void TheCanaryInAScopeAroundAnyLoggerMessageFailsTheCheck()
    {
        var canary = new LogCanary();
        var missed = new List<string>();

        foreach (var method in LoggerMessages())
        {
            var log = new LogRecorder();
            var logger = log.CreateLogger(method.DeclaringType!.FullName!);
            using (logger.BeginScope(new Dictionary<string, object?> { ["Note"] = "value " + canary.Value }))
            {
                method.Invoke(null, Arguments(method.GetParameters(), logger, canaryAt: -1, canary.Value));
            }

            if (canary.Find(log.Lines).Count == 0)
            {
                missed.Add(Name(method));
            }
        }

        Assert.IsEmpty(missed, "A scope's canary went through these without the check seeing it: " + string.Join(", ", missed));
    }

    [TestMethod]
    public void ALoggerMessageWithoutTheCanaryPassesTheCheck()
    {
        var canary = new LogCanary();
        var flagged = new List<string>();

        foreach (var method in LoggerMessages())
        {
            var log = new LogRecorder();
            method.Invoke(null, Arguments(method.GetParameters(), log.CreateLogger(method.DeclaringType!.FullName!), canaryAt: -1, canary.Value));

            flagged.AddRange(canary.Find(log.Lines));
        }

        Assert.IsEmpty(flagged);
    }

    [TestMethod]
    public async Task TheHostLogsNoCanaryFromAnEntraErrorAStateADisplayNameOrAForbiddenRequestsQuery()
    {
        var canary = new LogCanary();
        var log = new LogRecorder();
        using var entra = new LocalEntra { Roles = [], Name = canary.Value };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: services => services.AddSingleton<ILoggerProvider>(log));

        using (var client = factory.CreateHttpsClient())
        {
            var state = await ChallengeStateAsync(client);
            await PostCallbackAsync(client, new() { ["error"] = canary.Value, ["error_description"] = "AADSTS00000: " + canary.Value, ["state"] = state });
            await PostCallbackAsync(client, new() { ["error"] = "access_denied", ["state"] = canary.Value });
        }

        using (var client = factory.CreateHttpsClient())
        {
            await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
            using var page = await client.GetAsync(new Uri("/inventory?find=" + canary.Value, UriKind.Relative), TestContext.CancellationToken);
            Assert.AreEqual("/access-denied", page.Headers.Location?.AbsolutePath);
        }

        Assert.HasCount(3, log.WarningsFromTheApp, "Each request must leave its warning, or the check below sees nothing.");
        canary.AssertNotLogged(log.Lines);
    }

    [TestMethod]
    public async Task TheInventoryPageLogsNoCanaryFromTheExceptionOfAFailedLoad()
    {
        var canary = new LogCanary();
        var log = new LogRecorder();
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        var inventory = new InMemoryInventory().WithResource("app-visible-only-with-access");
        inventory.ListFailure = new TimeoutException("The database did not answer for " + canary.Value);
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: services =>
        {
            inventory.ReplaceRepositories(services);
            services.AddSingleton<ILoggerProvider>(log);
        });
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        await using (await RenderedPage.RenderAsync<Inventory>(circuit, "/inventory"))
        {
        }

        Assert.Contains("InventoryLoadFailed", log.WarningsFromTheApp.Select(line => line.EventName).ToList());
        canary.AssertNotLogged(log.Lines);
    }

    private async Task<string> ChallengeStateAsync(HttpClient client)
    {
        using var challenge = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);
        return QueryHelpers.ParseQuery(challenge.Headers.Location!.Query)["state"].ToString();
    }

    private async Task PostCallbackAsync(HttpClient client, Dictionary<string, string> fields)
    {
        using var form = new FormUrlEncodedContent(fields);
        using var callback = await client.PostAsync(new Uri("/signin-oidc", UriKind.Relative), form, TestContext.CancellationToken);
        Assert.AreEqual("/sign-in-failed", callback.Headers.Location?.OriginalString);
    }

    private static bool CarriesText(Type type) =>
        type == typeof(string) || type == typeof(object) || typeof(Exception).IsAssignableFrom(type);

    private static bool IsKnown(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        return typeof(ILogger).IsAssignableFrom(underlying)
            || underlying == typeof(LogLevel)
            || CarriesText(underlying)
            || underlying.IsEnum
            || KnownValueTypes.Contains(underlying);
    }

    private static object?[] Arguments(ParameterInfo[] parameters, ILogger logger, int canaryAt, string canary)
    {
        var arguments = new object?[parameters.Length];
        for (var index = 0; index < parameters.Length; index++)
        {
            var type = parameters[index].ParameterType;
            var text = index == canaryAt ? "value " + canary : "value";
            arguments[index] =
                typeof(ILogger).IsAssignableFrom(type) ? logger
                : type == typeof(LogLevel) ? LogLevel.Warning
                : type == typeof(string) || type == typeof(object) ? text
                : typeof(Exception).IsAssignableFrom(type) ? new InvalidOperationException(text)
                : type.IsValueType && Nullable.GetUnderlyingType(type) is null ? Activator.CreateInstance(type)
                : null;
        }

        return arguments;
    }

    private static List<MethodInfo> LoggerMessages()
    {
        const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        return [.. SolutionAssemblies()
            .SelectMany(assembly => assembly.GetTypes())
            .SelectMany(type => type.GetMethods(Declared))
            .Where(method => method.GetCustomAttribute<LoggerMessageAttribute>() is not null)];
    }

    private static List<Assembly> SolutionAssemblies()
    {
        var found = new Dictionary<string, Assembly>(StringComparer.Ordinal);
        // The Agents host is a second root: nothing the Web host loads reaches it.
        var pending = new Queue<Assembly>([typeof(Program).Assembly, Assembly.Load(Prefix + "Hosts.Agents")]);
        while (pending.TryDequeue(out var assembly))
        {
            if (!found.TryAdd(assembly.GetName().Name!, assembly))
            {
                continue;
            }

            foreach (var reference in assembly.GetReferencedAssemblies().Where(name => name.Name!.StartsWith(Prefix, StringComparison.Ordinal)))
            {
                pending.Enqueue(Assembly.Load(reference));
            }
        }

        return [.. found.Values];
    }

    /// <returns>"Type.Method" for each [LoggerMessage] in the sources, the type being the innermost one whose body holds it.</returns>
    private static List<string> DeclaredLoggerMessages()
    {
        var declared = new List<string>();
        foreach (var file in SourceFiles())
        {
            var text = File.ReadAllText(file);
            var bodies = new List<(string Type, int Open, int Close)>();
            foreach (Match declaration in TypeDeclaration().Matches(text))
            {
                var open = text.IndexOf('{', declaration.Index);
                if (open >= 0 && !text.AsSpan(declaration.Index, open - declaration.Index).Contains(';'))
                {
                    bodies.Add((declaration.Groups["type"].Value, open, ClosingBrace(text, open)));
                }
            }

            foreach (Match method in LoggerMessageMethod().Matches(text))
            {
                var type = bodies.Where(body => body.Open < method.Index && method.Index < body.Close).MaxBy(body => body.Open).Type ?? "?";
                declared.Add($"{type}.{method.Groups["method"].Value}");
            }
        }

        return [.. declared.Order(StringComparer.Ordinal)];
    }

    // Skips string and character literals and comments, so a brace inside one does not count.
    private static int ClosingBrace(string text, int open)
    {
        var depth = 0;
        for (var index = open; index < text.Length; index++)
        {
            switch (text[index])
            {
                case '{':
                    depth++;
                    break;
                case '}':
                    if (--depth == 0)
                    {
                        return index;
                    }

                    break;
                case '/' when index + 1 < text.Length && text[index + 1] == '/':
                    index = text.IndexOf('\n', index) is var lineEnd and >= 0 ? lineEnd : text.Length;
                    break;
                case '/' when index + 1 < text.Length && text[index + 1] == '*':
                    index = text.IndexOf("*/", index + 2, StringComparison.Ordinal) is var commentEnd and >= 0 ? commentEnd + 1 : text.Length;
                    break;
                case '"' when text.AsSpan(index).StartsWith("\"\"\""):
                    index = text.IndexOf("\"\"\"", index + 3, StringComparison.Ordinal) is var rawEnd and >= 0 ? rawEnd + 2 : text.Length;
                    break;
                case '"':
                    var verbatim = index > 0 && text[index - 1] == '@';
                    for (index++; index < text.Length; index++)
                    {
                        if (!verbatim && text[index] == '\\')
                        {
                            index++;
                        }
                        else if (text[index] == '"' && !(verbatim && index + 1 < text.Length && text[index + 1] == '"'))
                        {
                            break;
                        }
                        else if (verbatim && text[index] == '"')
                        {
                            index++;
                        }
                    }

                    break;
                case '\'':
                    index = text[index + 1] == '\\' ? text.IndexOf('\'', index + 3) : index + 2;
                    break;
                default:
                    break;
            }
        }

        return text.Length;
    }

    private static IEnumerable<string> SourceFiles()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Decasoft.DevOpsPlatform.slnx")))
        {
            root = root.Parent;
        }

        Assert.IsNotNull(root, "The repository root was not found above the test output.");
        var separator = Path.DirectorySeparatorChar;
        return SourceFolders
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root.FullName, folder), "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{separator}obj{separator}", StringComparison.Ordinal) && !path.Contains($"{separator}bin{separator}", StringComparison.Ordinal));
    }

    private static string Name(MethodInfo method)
    {
        var type = method.DeclaringType!.Name;
        var arity = type.IndexOf('`', StringComparison.Ordinal);
        return $"{(arity < 0 ? type : type[..arity])}.{method.Name}";
    }

    [GeneratedRegex(@"\[LoggerMessage\((?:[^""()]|""(?:[^""\\]|\\.)*"")*\)\]\s*(?:(?:public|private|internal|protected|static|partial)\s+)*void\s+(?<method>\w+)\s*\(", RegexOptions.ExplicitCapture)]
    private static partial Regex LoggerMessageMethod();

    [GeneratedRegex(@"\b(?:class|struct|record|interface)\s+(?<type>\w+)", RegexOptions.ExplicitCapture)]
    private static partial Regex TypeDeclaration();

    private sealed class LogCanary
    {
        private readonly SecretScanner _scanner;

        public LogCanary()
        {
            Value = "canary-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
            Forms = [Value, Value.ToUpperInvariant(), Value.ToLowerInvariant()];
            _scanner = new SecretScanner(CanarySet.FromValues(Forms), TimeProvider.System);
        }

        public string Value { get; }

        /// <summary>The canary as written and as a log sink or formatter could change its case.</summary>
        public IReadOnlyList<string> Forms { get; }

        /// <returns>Where the canary was logged, by category and event, never the line itself.</returns>
        public List<string> Find(IEnumerable<LogLine> lines) =>
            [.. lines.Where(line => _scanner.Scan(line.Everything).CanaryNotRuledOut).Select(line => $"{line.Category} ({line.EventName ?? "no event name"})")];

        public void AssertNotLogged(IEnumerable<LogLine> lines)
        {
            var found = Find(lines);
            Assert.IsEmpty(found, "The canary was logged by: " + string.Join(", ", found));
        }
    }
}
