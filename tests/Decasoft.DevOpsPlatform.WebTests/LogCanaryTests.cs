using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed partial class LogCanaryTests
{
    private const string Prefix = "Decasoft.DevOpsPlatform.";
    private static readonly string[] SourceFolders = ["src", "hosts"];

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void TheCheckReachesEveryLoggerMessageInTheSolution()
    {
        var declared = SourceFiles().Sum(file => LoggerMessageAttribute().Count(File.ReadAllText(file)));

        var found = LoggerMessages();

        Assert.IsGreaterThan(0, declared, "The source scan found no [LoggerMessage], so the comparison proves nothing.");
        Assert.HasCount(declared, found, "Every [LoggerMessage] in src/ and hosts/ must be reachable from the Web host's assemblies.");
        Assert.IsEmpty(found.Where(method => !method.IsStatic).Select(Name).ToList(), "The check invokes static [LoggerMessage] methods only.");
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

                var log = new LogRecorder();
                method.Invoke(null, Arguments(parameters, log.CreateLogger(method.DeclaringType!.FullName!), index, canary.Value));

                if (canary.Find(log.Lines).Count == 0)
                {
                    missed.Add($"{Name(method)}({parameters[index].Name})");
                }
            }
        }

        Assert.IsEmpty(missed, "The canary went through these without the check seeing it: " + string.Join(", ", missed));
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
    public async Task TheHostLogsNoCanaryThatArrivesInARequestOrAToken()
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
        var pending = new Queue<Assembly>([typeof(Program).Assembly]);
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

    private static string Name(MethodInfo method) => $"{method.DeclaringType!.FullName}.{method.Name}";

    [GeneratedRegex(@"^\s*\[LoggerMessage\b", RegexOptions.Multiline)]
    private static partial Regex LoggerMessageAttribute();

    private sealed class LogCanary
    {
        private readonly SecretScanner _scanner;

        public LogCanary()
        {
            Value = "canary-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
            _scanner = new SecretScanner(CanarySet.FromValues([Value]), TimeProvider.System);
        }

        public string Value { get; }

        /// <returns>Where the canary was logged, by category and event, never the line itself.</returns>
        public List<string> Find(IEnumerable<LogLine> lines) =>
            [.. lines.Where(line => _scanner.Scan(line.Everything).CanaryFound).Select(line => $"{line.Category} ({line.EventName ?? "no event name"})")];

        public void AssertNotLogged(IEnumerable<LogLine> lines)
        {
            var found = Find(lines);
            Assert.IsEmpty(found, "The canary was logged by: " + string.Join(", ", found));
        }
    }
}
