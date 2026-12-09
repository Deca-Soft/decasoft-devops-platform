using System.Text;
using Decasoft.DevOpsPlatform.Application.Operations;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Secrets;

/// <summary>
/// Scans a fixed text with no real data when the host starts, so the code the scanner runs is compiled before the first real
/// scan: with no warm-up, that scan also pays for compiling it and can run out of time on ordinary text (docs/23 §9).
/// </summary>
public sealed partial class SecretScannerWarmUp(IBackgroundOperationRunner runner, TimeProvider time, ILogger<SecretScannerWarmUp> logger)
{
    public const string Complete = "complete";
    public const string OutOfTime = "out_of_time";
    public const string TextTooLong = "text_too_long";

    public const int MostScans = 3;

    private const int Repeats = 2;

    /// <summary>Every shape the copies and detectors read, repeated so each per-line step runs many times.</summary>
    public static string Text { get; } = BuildText();

    /// <summary>The one warm-up the host runs at start and the timing tests run before they measure.</summary>
    public static SecretScannerWarmUpResult Run(ISecretScanner scanner)
    {
        ArgumentNullException.ThrowIfNull(scanner);

        // The budget counts compiling too: on slow hosting a cold scan can run out of time before every detector ran, and a
        // detector that never ran is still not compiled.
        var scans = 1;
        var scan = scanner.Scan(Text);
        while (scan.Incomplete == ScanLimit.OutOfTime && scans < MostScans)
        {
            scan = scanner.Scan(Text);
            scans++;
        }

        return new SecretScannerWarmUpResult(scans, scan.Incomplete);
    }

    /// <summary>Never throws: a warm-up that fails or runs out of time is logged, and the host starts all the same.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var started = time.GetTimestamp();
        try
        {
            var result = await runner.RunAsync<ISecretScanner, SecretScannerWarmUpResult>(
                (scanner, _) => Task.FromResult(Run(scanner)), cancellationToken).ConfigureAwait(false);
            var elapsed = Milliseconds(started);
            LogWarmedUp(logger, result.Outcome == Complete ? LogLevel.Information : LogLevel.Warning, elapsed, result.Scans, result.Outcome);
        }
#pragma warning disable CA1031 // A warm-up is only a head start for the first real scan; its failure must never stop the host.
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            var elapsed = Milliseconds(started);
            LogWarmUpFailed(logger, elapsed, error.GetType().Name);
        }
    }

    private double Milliseconds(long started) => Math.Round(time.GetElapsedTime(started).TotalMilliseconds, 1);

    // Built at run time, so no line sits in the source in a shape a push scanner would flag; none of it is a real credential.
    private static string BuildText()
    {
        var base64 = Convert.ToBase64String("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz"u8);
        var basic = Convert.ToBase64String("example:example"u8);
        string[] lines =
        [
            "Replace <placeholder> with the value.",
            "2026-01-01 00:00:00 10.0.0.4 GET /search q=storage%20account&amp;page=2 443 - \"Mozilla/5.0\" C:\\inetpub\\logs\\LogFiles\\W3SVC1\\u_ex260101.log 200 0 0 182",
            "The password is rotated every 90 days; ask the owner of kv-example. Pros: fast. Contra: slow.",
            "La contrase\u00F1a est\u00E1 en el vault del equipo; el script corre contra el servidor de pruebas.",
            "  - script: dotnet test --configuration Release -p:TreatWarningsAsErrors=true",
            "{\"name\": \"db-password\", \"enabled\": true, \"value\": \"\\u0078\\u0079\", \"tags\": {\"owner\": \"team-example\"}}",
            "{\"attributes\": {\"name\": \"db\", \"value\": \"x\"}, \"sensitive_attributes\": [[{\"type\": \"get_attr\", \"value\": \"value\"}]]},",
            "  + administrator_login_password = (sensitive value)",
            "x = <sensitive> <sensitive>",
            "curl -H \"Authorization: Bearer $TOKEN\" https://management.azure.com/",
            "curl -H \"Authorization: Basic " + basic + "\" https://example.invalid/",
            "[\"mysql\",\"-u\",\"admin\",\"-p\",\"example_db\"] openssl -k example -password-token-secret- machine example.invalid login someone",
            "<td>password</td><td>see the vault</td>",
            "user\tpassword",
            "| db-password | data team | 90 days |",
            "\"id\": \"https://kv.vault.azure.net/secrets/example\", auth: " + base64,
            "[72, 101, 108, 108, 111, 32, 119, 111, 114, 108, 100] \\x48\\x65\\x6c\\x6c\\x6f %48%65%6C%6C%6F &#72;&#101;&#108; \u001B]0;title\u0007",
            "```",
            "Name                           Value",
            "----                           -----",
            "PATH                           /usr/bin",
            "...",
            "VAR\u200B_EXAMPLE                   C:\\Windows\\example",
            "Azure SQL\u200B Admin Port For Prod C:\\Windows\\example",
            "```",
            "the new password",
            "Tq7abc9x9 is not a password, only an example of a token on its own line.",
            "The script runs against the test server, and the deployment waits for the approval of the owner of the project.",
        ];
        var block = string.Join('\n', lines) + "\n";
        var text = new StringBuilder(block.Length * Repeats);
        for (var repeat = 0; repeat < Repeats; repeat++)
        {
            text.Append(block);
        }

        return text.ToString();
    }

    [LoggerMessage(EventId = 1, EventName = "SecretScannerWarmedUp",
        Message = "The secret scanner's start-up warm-up took {ElapsedMilliseconds} ms over {Scans} scans: {Outcome}.")]
    private static partial void LogWarmedUp(ILogger logger, LogLevel level, double elapsedMilliseconds, int scans, string outcome);

    [LoggerMessage(EventId = 2, EventName = "SecretScannerWarmUpFailed", Level = LogLevel.Warning,
        Message = "The secret scanner's start-up warm-up failed with {ErrorType} after {ElapsedMilliseconds} ms; the host starts all the same.")]
    private static partial void LogWarmUpFailed(ILogger logger, double elapsedMilliseconds, string errorType);
}

/// <param name="Scans">One, or more while each ran out of time, up to <see cref="SecretScannerWarmUp.MostScans"/>.</param>
/// <param name="Incomplete">The last scan's.</param>
public sealed record SecretScannerWarmUpResult(int Scans, ScanLimit? Incomplete)
{
    public string Outcome => Incomplete switch
    {
        ScanLimit.OutOfTime => SecretScannerWarmUp.OutOfTime,
        ScanLimit.TextTooLong => SecretScannerWarmUp.TextTooLong,
        _ => SecretScannerWarmUp.Complete,
    };
}
