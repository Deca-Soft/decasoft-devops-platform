using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;

namespace Decasoft.DevOpsPlatform.Tools.SecretClassifierProbe;

public sealed record MeasureSettings(string ModelDirectory, string Variant, string DataDirectory, string Output, int Threads, bool Arena);

public sealed record TestRow(string Id, string Source, string Group, int Label, string Text);

public sealed record ParityRow(string Id, int[] Ids, float ScoreFp32, float ScoreQuantized);

public sealed record NoiseSample(string Source, string Text);

internal static class Measurement
{
    private static readonly double[] Thresholds = [0.5, 0.7, 0.9];
    private static readonly int[] MessageSizes = [1024, 16 * 1024, 64 * 1024];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static int Run(MeasureSettings settings)
    {
        var memory = new List<object> { Snapshot("start") };
        var card = JsonSerializer.Deserialize<ModelCard>(File.ReadAllText(Path.Combine(settings.ModelDirectory, "probe.json")), Json)!;
        var modelFile = Path.Combine(settings.ModelDirectory, settings.Variant == "int8" ? "model.int8.onnx" : "model.onnx");

        var loadClock = Stopwatch.StartNew();
        var tokenizer = ModelTokenizer.Load(card, settings.ModelDirectory);
        memory.Add(Snapshot("tokenizer loaded"));
        using var options = new SessionOptions
        {
            IntraOpNumThreads = settings.Threads,
            InterOpNumThreads = 1,
            EnableCpuMemArena = settings.Arena,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
        };
        using var session = new InferenceSession(modelFile, options);
        var loadMs = loadClock.Elapsed.TotalMilliseconds;
        memory.Add(Snapshot("session created"));
        var classifier = new Classifier(session, tokenizer);

        var test = ReadJsonLines<TestRow>(Path.Combine(settings.DataDirectory, "test.jsonl"));
        var rules = ReadJsonLines<RuleRow>(Path.Combine(settings.DataDirectory, "rules-test.jsonl")).ToDictionary(row => row.Id, row => row.Rules);
        var parity = ReadJsonLines<ParityRow>(Path.Combine(settings.ModelDirectory, "parity.jsonl")).ToDictionary(row => row.Id);

        var scored = new List<(TestRow Row, double Score)>();
        var mismatched = new List<string>();
        var maxScoreGap = 0.0;
        foreach (var row in test)
        {
            var ids = tokenizer.Encode(row.Text);
            if (parity.TryGetValue(row.Id, out var expected))
            {
                if (!ids.SequenceEqual(expected.Ids))
                {
                    mismatched.Add(row.Id);
                }

                var score = classifier.Score(ids);
                maxScoreGap = Math.Max(maxScoreGap, Math.Abs(score - (settings.Variant == "int8" ? expected.ScoreQuantized : expected.ScoreFp32)));
                scored.Add((row, score));
            }
            else
            {
                scored.Add((row, classifier.Score(ids)));
            }
        }

        memory.Add(Snapshot("test split scored"));

        var samples = ReadJsonLines<NoiseSample>(Path.Combine(settings.DataDirectory, "noise-samples.jsonl"));
        var noise = samples.Select(sample =>
        {
            var heldOut = scored.Where(item => item.Row.Source == sample.Source).ToList();
            var whole = classifier.Score(tokenizer.Encode(sample.Text));
            return new
            {
                sample.Source,
                HeldOutLines = heldOut.Count,
                Flagged = Thresholds.ToDictionary(
                    threshold => threshold.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
                    threshold => heldOut.Count(item => item.Score >= threshold)),
                WholeSampleScore = whole,
            };
        }).ToList();

        var latency = MessageSizes.Select(bytes => Latency(text => classifier.Score(tokenizer.Encode(text)), tokenizer, LatencyText(samples, bytes), bytes)).ToList();
        memory.Add(Snapshot("latency measured"));

        var result = new
        {
            card.Name,
            settings.Variant,
            settings.Threads,
            settings.Arena,
            ModelBytes = new FileInfo(modelFile).Length,
            TokenizerBytes = new FileInfo(Path.Combine(settings.ModelDirectory, card.TokenizerFile)).Length
                + (card.MergesFile is null ? 0 : new FileInfo(Path.Combine(settings.ModelDirectory, card.MergesFile)).Length),
            LoadMs = loadMs,
            Parity = new { Rows = parity.Count, TokenMismatches = mismatched.Count, FirstMismatches = mismatched.Take(10), MaxScoreGap = maxScoreGap },
            Metrics = Thresholds.Select(threshold => new
            {
                Threshold = threshold,
                All = Counts(scored, threshold),
                PassedByRules = Counts(scored.Where(item => !rules[item.Row.Id]), threshold),
                ByGroup = scored.GroupBy(item => item.Row.Group).OrderBy(group => group.Key, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => new { Rows = group.Count(), Flagged = group.Count(item => item.Score >= threshold) }),
                Wrong = scored.Where(item => (item.Score >= threshold) != (item.Row.Label == 1))
                    .Select(item => new { item.Row.Id, item.Row.Source, item.Row.Group, item.Row.Label, item.Score, Rules = rules[item.Row.Id] }),
            }),
            NoiseSamples = noise,
            Latency = latency,
            Memory = memory,
        };
        File.WriteAllText(settings.Output, JsonSerializer.Serialize(result, Json));
        Console.WriteLine($"{card.Name} {settings.Variant}: {scored.Count} rows, {mismatched.Count} token mismatches, max score gap {maxScoreGap:0.0000}");
        return 0;
    }

    public static int RunMessages(MeasureSettings settings)
    {
        var card = JsonSerializer.Deserialize<ModelCard>(File.ReadAllText(Path.Combine(settings.ModelDirectory, "probe.json")), Json)!;
        var modelFile = Path.Combine(settings.ModelDirectory, settings.Variant == "int8" ? "model.int8.onnx" : "model.onnx");
        var tokenizer = ModelTokenizer.Load(card, settings.ModelDirectory);
        using var options = new SessionOptions { IntraOpNumThreads = settings.Threads, InterOpNumThreads = 1 };
        using var session = new InferenceSession(modelFile, options);
        var classifier = new Classifier(session, tokenizer);

        var messages = ReadJsonLines<TestRow>(Path.Combine(settings.DataDirectory, "messages.jsonl"));
        var rules = ReadJsonLines<RuleRow>(Path.Combine(settings.DataDirectory, "rules-messages.jsonl")).ToDictionary(row => row.Id, row => row.Rules);
        var byWindow = messages.Select(message => (Row: message, Score: classifier.Score(tokenizer.Encode(message.Text)))).ToList();

        // The model was trained on single lines, so a message is also scored line by line, keeping the highest score.
        var byLine = messages.Select(message => (Row: message, Score: ScoreLines(classifier, tokenizer, message.Text))).ToList();

        using var oneThread = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
        using var latencySession = new InferenceSession(modelFile, oneThread);
        var latencyClassifier = new Classifier(latencySession, tokenizer);
        var samples = ReadJsonLines<NoiseSample>(Path.Combine(settings.DataDirectory, "noise-samples.jsonl"));
        var lineLatency = MessageSizes
            .Select(bytes => Latency(text => ScoreLines(latencyClassifier, tokenizer, text), tokenizer, LatencyText(samples, bytes), bytes))
            .ToList();

        var result = new
        {
            card.Name,
            settings.Variant,
            Messages = messages.Count,
            WithheldByRules = rules.Count(rule => rule.Value),
            Modes = new[] { ("windows", byWindow), ("lines", byLine) }.Select(mode => new
            {
                Mode = mode.Item1,
                Metrics = Thresholds.Select(threshold => new
                {
                    Threshold = threshold,
                    All = Counts(mode.Item2, threshold),
                    PassedByRules = Counts(mode.Item2.Where(item => !rules[item.Row.Id]), threshold),
                    ByGroup = mode.Item2.GroupBy(item => (item.Row.Group, item.Row.Label)).OrderBy(group => group.Key.Group, StringComparer.Ordinal)
                        .ThenBy(group => group.Key.Label)
                        .Select(group => new { group.Key.Group, group.Key.Label, Rows = group.Count(), Flagged = group.Count(item => item.Score >= threshold) }),
                }),
            }),
            NoiseSamplesLineByLine = samples.Select(sample =>
            {
                var scores = Lines(sample.Text).Where(line => !string.IsNullOrWhiteSpace(line))
                    .Select(line => classifier.Score(tokenizer.Encode(line))).ToList();
                return new { sample.Source, Lines = scores.Count, Flagged = Thresholds.Select(threshold => scores.Count(score => score >= threshold)), Max = scores.Max() };
            }),
            LineByLineLatencyOneThread = lineLatency,
            Memory = Snapshot("after line-by-line latency"),
        };
        File.WriteAllText(settings.Output, JsonSerializer.Serialize(result, Json));
        Console.WriteLine($"{card.Name} {settings.Variant}: {messages.Count} messages");
        return 0;
    }

    private static object Counts(IEnumerable<(TestRow Row, double Score)> scored, double threshold)
    {
        int truePositives = 0, falsePositives = 0, falseNegatives = 0, trueNegatives = 0;
        foreach (var (row, score) in scored)
        {
            var flagged = score >= threshold;
            if (row.Label == 1)
            {
                truePositives += flagged ? 1 : 0;
                falseNegatives += flagged ? 0 : 1;
            }
            else
            {
                falsePositives += flagged ? 1 : 0;
                trueNegatives += flagged ? 0 : 1;
            }
        }

        return new
        {
            TruePositives = truePositives,
            FalsePositives = falsePositives,
            FalseNegatives = falseNegatives,
            TrueNegatives = trueNegatives,
            Precision = truePositives + falsePositives == 0 ? double.NaN : (double)truePositives / (truePositives + falsePositives),
            Recall = truePositives + falseNegatives == 0 ? double.NaN : (double)truePositives / (truePositives + falseNegatives),
        };
    }

    private static object Latency(Func<string, double> score, ModelTokenizer tokenizer, string text, int bytes)
    {
        var iterations = bytes switch { <= 1024 => 100, <= 16 * 1024 => 30, _ => 12 };
        for (var warmUp = 0; warmUp < 2; warmUp++)
        {
            score(text);
        }

        var timings = new double[iterations];
        for (var iteration = 0; iteration < iterations; iteration++)
        {
            var clock = Stopwatch.StartNew();
            score(text);
            timings[iteration] = clock.Elapsed.TotalMilliseconds;
        }

        Array.Sort(timings);
        var tokens = tokenizer.Encode(text).Count;
        return new
        {
            Bytes = Encoding.UTF8.GetByteCount(text),
            Tokens = tokens,
            Chunks = tokenizer.Chunks(tokenizer.Encode(text)).Count,
            Iterations = iterations,
            P50Ms = Percentile(timings, 0.50),
            P95Ms = Percentile(timings, 0.95),
        };
    }

    private static double ScoreLines(Classifier classifier, ModelTokenizer tokenizer, string text) =>
        Lines(text).Where(line => !string.IsNullOrWhiteSpace(line)).Select(line => classifier.Score(tokenizer.Encode(line))).DefaultIfEmpty(0).Max();

    // Every line break ReadableText recognises, so a line here is a line to the scanner.
    private static string[] Lines(string text) => text.Split(["\r\n", "\r", "\n", "\u0085", "\u2028", "\u2029"], StringSplitOptions.None);

    private static double Percentile(double[] sorted, double quantile) => sorted[(int)Math.Ceiling(quantile * sorted.Length) - 1];

    private static string LatencyText(List<NoiseSample> samples, int bytes)
    {
        var all = string.Join('\n', samples.Select(sample => sample.Text));
        var text = new StringBuilder();
        while (Encoding.UTF8.GetByteCount(text.ToString()) < bytes)
        {
            text.Append(all).Append('\n');
        }

        var result = text.ToString();
        while (Encoding.UTF8.GetByteCount(result) > bytes)
        {
            result = result[..^Math.Max(1, (Encoding.UTF8.GetByteCount(result) - bytes) / 2)];
        }

        return result;
    }

    private static object Snapshot(string stage)
    {
        using var process = Process.GetCurrentProcess();
        return new
        {
            Stage = stage,
            WorkingSetMb = process.WorkingSet64 / 1048576.0,
            PrivateMb = process.PrivateMemorySize64 / 1048576.0,
            PeakWorkingSetMb = process.PeakWorkingSet64 / 1048576.0,
            ManagedMb = GC.GetTotalMemory(forceFullCollection: false) / 1048576.0,
        };
    }

    private static List<T> ReadJsonLines<T>(string path) =>
        File.ReadLines(path).Where(line => line.Length > 0).Select(line => JsonSerializer.Deserialize<T>(line, Json)!).ToList();

    public sealed record RuleRow(string Id, bool Rules);

    private sealed class Classifier(InferenceSession session, ModelTokenizer tokenizer)
    {
        private static readonly string[] OutputNames = ["logits"];

        public double Score(IReadOnlyList<int> ids)
        {
            var best = 0.0;
            foreach (var chunk in tokenizer.Chunks(ids))
            {
                var shape = new long[] { 1, chunk.Length };
                var mask = new long[chunk.Length];
                Array.Fill(mask, 1L);
                using var inputIds = OrtValue.CreateTensorValueFromMemory(chunk, shape);
                using var attentionMask = OrtValue.CreateTensorValueFromMemory(mask, shape);
                using var runOptions = new RunOptions();
                using var outputs = session.Run(runOptions, ["input_ids", "attention_mask"], [inputIds, attentionMask], OutputNames);
                var logits = outputs[0].GetTensorDataAsSpan<float>();
                best = Math.Max(best, 1.0 / (1.0 + Math.Exp(logits[0] - logits[1])));
            }

            return best;
        }
    }
}
