using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Secrets;

namespace Decasoft.DevOpsPlatform.Tools.SecretClassifierProbe;

internal static class FileScan
{
    public static int Run(string[] paths)
    {
        var scanner = new SecretScanner(CanarySet.None, TimeProvider.System);
        var files = paths.SelectMany(path => Directory.Exists(path)
                ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                    .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                : [path])
            .Order(StringComparer.Ordinal)
            .ToList();

        var dirty = 0;
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            var hits = scanner.Scan(text).Hits.Select(hit => $"{hit.Kind} at line {LineOf(text, hit.Start)}").ToList();
            if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                using var document = JsonDocument.Parse(text);
                hits.AddRange(scanner.ScanJson(document.RootElement).Hits.Select(hit => $"{hit.Kind} in JSON string {hit.StringIndex}"));
            }

            Console.WriteLine(hits.Count == 0 ? $"clean  {file}" : $"HIT    {file}: {string.Join(", ", hits)}");
            dirty += hits.Count == 0 ? 0 : 1;
        }

        Console.WriteLine($"{files.Count} files, {dirty} with hits");
        return dirty == 0 ? 0 : 1;
    }

    private static int LineOf(string text, int offset) => text.AsSpan(0, Math.Min(offset, text.Length)).Count('\n') + 1;
}
