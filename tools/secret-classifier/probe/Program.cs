using System.Globalization;
using Decasoft.DevOpsPlatform.Tools.SecretClassifierProbe;

return args switch
{
    ["export-corpus", var testsAssembly, var output] => CorpusExport.Run(testsAssembly, output),
    ["scan-files", .. var paths] when paths.Length > 0 => FileScan.Run(paths),
    ["label-rules", var input, var output] => RuleLabels.Run(input, output),
    ["measure", var modelDirectory, var variant, var dataDirectory, var output, .. var rest] =>
        Measurement.Run(new MeasureSettings(modelDirectory, variant, dataDirectory, output, Threads(rest), !rest.Contains("--no-arena"))),
    ["measure-messages", var modelDirectory, var variant, var dataDirectory, var output] =>
        Measurement.RunMessages(new MeasureSettings(modelDirectory, variant, dataDirectory, output, Threads: 4, Arena: true)),
    _ => Usage(),
};

static int Threads(string[] rest)
{
    var index = Array.IndexOf(rest, "--threads");
    return index >= 0 ? int.Parse(rest[index + 1], CultureInfo.InvariantCulture) : 1;
}

static int Usage()
{
    Console.Error.WriteLine("""
        usage:
          export-corpus <Decasoft.DevOpsPlatform.UnitTests.dll> <corpus.jsonl>
          scan-files <file or directory>...
          label-rules <rows.jsonl> <rules.jsonl>
          measure <model directory> <fp32|int8> <data directory> <result.json> [--threads <n>] [--no-arena]
          measure-messages <model directory> <fp32|int8> <data directory> <result.json>
        """);
    return 2;
}
