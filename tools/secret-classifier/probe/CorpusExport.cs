using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace Decasoft.DevOpsPlatform.Tools.SecretClassifierProbe;

// Reads the rows through the test classes themselves, so the placeholder secrets are the ones FakeSecrets builds at run time.
internal static class CorpusExport
{
    private const string Namespace = "Decasoft.DevOpsPlatform.UnitTests.Secrets.";

    private static readonly (string Type, string Property, string Source)[] Lists =
    [
        ("EvasionCorpusTests", "Rows", "evasion"),
        ("ProseForAskLayerTests", "Rows", "prose"),
        ("EvasionCorpusTests", "KnownGaps", "known-gap"),
        ("NoiseCorpusTests", "Rows", "noise"),
        ("NoiseCorpusTests", "SampleLines", "sample-1"),
        ("NoiseCorpusTests", "SecondSampleLines", "sample-2"),
        ("NoiseCorpusTests", "ThirdSampleLines", "sample-3"),
        ("NoiseCorpusTests", "FourthSampleLines", "sample-4"),
    ];

    public static int Run(string testsAssembly, string output)
    {
        var path = Path.GetFullPath(testsAssembly);
        var context = new TestsLoadContext(path);
        var assembly = context.LoadFromAssemblyPath(path);

        using var writer = new StreamWriter(output);
        foreach (var (typeName, propertyName, source) in Lists)
        {
            var property = assembly.GetType(Namespace + typeName, throwOnError: true)!
                .GetProperty(propertyName, BindingFlags.Public | BindingFlags.Static);
            if (property is null)
            {
                Console.WriteLine($"{source}: {typeName}.{propertyName} does not exist on this commit, skipped");
                continue;
            }

            var count = 0;
            foreach (var row in (IEnumerable<object[]>)property.GetValue(null)!)
            {
                var (label, text) = row switch
                {
                    [string name, string before, string value, string after] => (name, before + value + after),
                    [string name, string line] => (name, line),
                    [int index, string line] => ($"line {index}", line),
                    _ => throw new InvalidDataException($"{source}: a row of {row.Length} items"),
                };
                writer.WriteLine(JsonSerializer.Serialize(new CorpusRow(source, label, text)));
                count++;
            }

            Console.WriteLine($"{source}: {count}");
        }

        return 0;
    }

    private sealed class TestsLoadContext(string mainAssembly) : AssemblyLoadContext(isCollectible: false)
    {
        private readonly AssemblyDependencyResolver _resolver = new(mainAssembly);

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var path = _resolver.ResolveAssemblyToPath(assemblyName);
            return path is null ? null : LoadFromAssemblyPath(path);
        }
    }
}

public sealed record CorpusRow(string Source, string Label, string Text);
