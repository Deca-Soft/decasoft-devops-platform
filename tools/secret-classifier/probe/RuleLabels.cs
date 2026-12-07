using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Secrets;

namespace Decasoft.DevOpsPlatform.Tools.SecretClassifierProbe;

// Marks each row the rules already withhold, so the classifier is also measured on the text it would really see.
internal static class RuleLabels
{
    public static int Run(string input, string output)
    {
        var scanner = new SecretScanner(CanarySet.None, TimeProvider.System);
        using var writer = new StreamWriter(output);
        var count = 0;
        var withheld = 0;
        foreach (var line in File.ReadLines(input))
        {
            using var row = JsonDocument.Parse(line);
            var id = row.RootElement.GetProperty("id").GetString();
            var found = scanner.Scan(row.RootElement.GetProperty("text").GetString()!).Found;
            writer.WriteLine(JsonSerializer.Serialize(new { id, rules = found }));
            count++;
            withheld += found ? 1 : 0;
        }

        Console.WriteLine($"{count} rows, {withheld} withheld by the rules");
        return 0;
    }
}
