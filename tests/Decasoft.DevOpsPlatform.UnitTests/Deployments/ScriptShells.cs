using System.Diagnostics;
using System.Text;

namespace Decasoft.DevOpsPlatform.UnitTests.Deployments;

/// <summary>
/// Finds bash and pwsh and runs a generated script with a fake <c>az</c> first on PATH that records every call. On Windows
/// bash is Git's (System32's bash.exe is WSL, which may have no distribution).
/// </summary>
internal static class ScriptShells
{
    public const string Bash = "bash";
    public const string PowerShell = "pwsh";

    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(60);

    public static string? Find(string shell) => shell == Bash ? FindBash() : FindOnPath(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh");

    /// <summary>Inconclusive with the reason when the shell is missing: a script that was not parsed or run never passes.</summary>
    public static string Require(string shell)
    {
        var found = Find(shell);
        if (found is null)
        {
            Assert.Inconclusive(shell == Bash
                ? "bash was not found: on Windows install Git for Windows; Linux CI agents have it."
                : "pwsh was not found on PATH: install PowerShell 7; Linux CI agents have it.");
        }

        return found!;
    }

    public static async Task<Run> ParseAsync(string shell, string scriptPath, CancellationToken cancellationToken)
    {
        var executable = Require(shell);
        if (shell == Bash)
        {
            return await RunAsync(executable, ["-n", ToShellPath(scriptPath)], Path.GetDirectoryName(scriptPath)!, [], cancellationToken);
        }

        var checker = Path.Combine(Path.GetDirectoryName(scriptPath)!, "parse-check.ps1");
        await File.WriteAllTextAsync(checker, ParseChecker, cancellationToken);
        return await RunAsync(
            executable,
            ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", checker],
            Path.GetDirectoryName(scriptPath)!,
            new Dictionary<string, string?> { ["DEVOPSAPP_SCRIPT_TO_PARSE"] = scriptPath },
            cancellationToken);
    }

    /// <summary>
    /// Runs the script in its folder with PATH holding only the fake az and, for bash, the folder of bash's own tools.
    /// <paramref name="input"/> is what the operator types; null closes standard input at once.
    /// </summary>
    public static async Task<Run> RunWithFakeAzAsync(string shell, string folder, CancellationToken cancellationToken, string? input = null)
    {
        var executable = Require(shell);
        var fakes = Path.Combine(folder, "fake-bin");
        Directory.CreateDirectory(fakes);
        var log = Path.Combine(folder, "az-calls.log");
        WriteFakeAz(shell, fakes);

        var path = shell == Bash
            ? string.Join(Path.PathSeparator, fakes, OperatingSystem.IsWindows() ? Path.GetDirectoryName(executable)! : "/usr/bin:/bin")
            : fakes;
        var environment = new Dictionary<string, string?>
        {
            ["PATH"] = path,
            ["FAKE_AZ_LOG"] = ToShellPath(log),
        };

        var run = shell == Bash
            ? await RunAsync(executable, ["deploy.sh"], folder, environment, cancellationToken, input)
            : await RunAsync(executable, RunPowerShellScript(folder), folder, environment, cancellationToken, input);
        return run with { AzCalls = ReadCalls(log) };
    }

    /// <summary>
    /// Runs deploy.ps1 in Windows PowerShell 5.1, with PATH holding only a fake az.ps1 that records every call. Inconclusive
    /// when powershell.exe is missing; call it only on Windows.
    /// </summary>
    public static async Task<Run> RunInWindowsPowerShellAsync(string folder, string? input, CancellationToken cancellationToken)
    {
        var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(executable))
        {
            Assert.Inconclusive("Windows PowerShell 5.1 (powershell.exe) was not found.");
        }

        var fakes = Path.Combine(folder, "fake-bin");
        Directory.CreateDirectory(fakes);
        var log = Path.Combine(folder, "az-calls.log");
        File.WriteAllText(Path.Combine(fakes, "az.ps1"), RecordArguments);
        var environment = new Dictionary<string, string?>
        {
            ["PATH"] = fakes,
            ["FAKE_AZ_LOG"] = log,
            // Started from pwsh 7 (as heavy-run starts every gate), 5.1 inherits 7's module path and finds no Get-FileHash;
            // unset, 5.1 builds its own.
            ["PSModulePath"] = null,
        };

        var run = await RunAsync(executable, RunPowerShellScript(folder), folder, environment, cancellationToken, input);
        return run with { AzCalls = ReadCalls(log) };
    }

    /// <summary>
    /// Runs deploy.ps1 in pwsh on Windows against a fake <c>az.cmd</c> shaped like the Azure CLI's own, so cmd.exe reads the
    /// arguments again: they are expanded inside a parenthesised block before the recorder sees them.
    /// </summary>
    public static async Task<Run> RunWithFakeAzCmdAsync(string folder, string? input, CancellationToken cancellationToken)
    {
        var executable = Require(PowerShell);
        var fakes = Path.Combine(folder, "fake-bin");
        Directory.CreateDirectory(fakes);
        var log = Path.Combine(folder, "az-calls.log");
        File.WriteAllText(Path.Combine(fakes, "az-record.ps1"), RecordArguments);
        File.WriteAllText(Path.Combine(fakes, "az.cmd"), """
            @IF EXIST "%~dp0\az-record.ps1" (
              SET AZ_INSTALLER=MSI
              "%FAKE_AZ_PWSH%" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0\az-record.ps1" %*
            ) ELSE (
              echo The recorder is missing.
              exit /b 1
            )

            """.ReplaceLineEndings("\r\n"));

        var environment = new Dictionary<string, string?>
        {
            ["PATH"] = fakes,
            ["FAKE_AZ_LOG"] = log,
            ["FAKE_AZ_PWSH"] = executable,
        };

        var run = await RunAsync(executable, RunPowerShellScript(folder), folder, environment, cancellationToken, input);
        return run with { AzCalls = ReadCalls(log) };
    }

    private static string[] RunPowerShellScript(string folder) => ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(folder, "deploy.ps1")];

    private const string RecordArguments = """
        $parts = @('CALL') + @($args | ForEach-Object { [string]$_ })
        [System.IO.File]::AppendAllText($env:FAKE_AZ_LOG, (($parts | ForEach-Object { $_ + [char]0 }) -join ''))
        exit 0
        """;

    private const string ParseChecker = """
        $tokens = $null
        $errors = $null
        $text = [System.IO.File]::ReadAllText($env:DEVOPSAPP_SCRIPT_TO_PARSE)
        $null = [System.Management.Automation.Language.Parser]::ParseInput($text, [ref]$tokens, [ref]$errors)
        foreach ($parseError in $errors) { [Console]::Out.WriteLine($parseError.Message) }
        exit $errors.Count
        """;

    // NUL-separated, each call starting with CALL, so an argument holding a line break is recorded whole.
    private static void WriteFakeAz(string shell, string folder)
    {
        if (shell == PowerShell && OperatingSystem.IsWindows())
        {
            File.WriteAllText(Path.Combine(folder, "az.ps1"), RecordArguments);
            return;
        }

        var fake = Path.Combine(folder, "az");
        File.WriteAllText(fake, "#!/bin/bash\nprintf '%s\\0' CALL \"$@\" >> \"$FAKE_AZ_LOG\"\nexit 0\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static List<List<string>> ReadCalls(string log)
    {
        var calls = new List<List<string>>();
        if (!File.Exists(log))
        {
            return calls;
        }

        foreach (var part in File.ReadAllText(log, Encoding.UTF8).Split('\0', StringSplitOptions.None).SkipLast(1))
        {
            if (part == "CALL")
            {
                calls.Add([]);
            }
            else
            {
                calls[^1].Add(part);
            }
        }

        return calls;
    }

    private static async Task<Run> RunAsync(
        string executable,
        string[] arguments,
        string folder,
        Dictionary<string, string?> environment,
        CancellationToken cancellationToken,
        string? input = null)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in environment)
        {
            if (value is null)
            {
                start.Environment.Remove(name);
            }
            else
            {
                start.Environment[name] = value;
            }
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RunTimeout);
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{executable} did not start.");
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var error = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await WriteInputAsync(process, input, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        return new Run(process.ExitCode, await output, await error, []);
    }

    // A script that stops before its prompt may have closed the pipe already; what it would have read no longer matters.
    private static async Task WriteInputAsync(Process process, string? input, CancellationToken cancellationToken)
    {
        try
        {
            if (input is not null)
            {
                await process.StandardInput.WriteAsync(input.AsMemory(), cancellationToken);
            }

            process.StandardInput.Close();
        }
        catch (IOException)
        {
        }
    }

    private static string? FindBash()
    {
        if (!OperatingSystem.IsWindows())
        {
            return FindOnPath("bash");
        }

        var roots = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(folder => File.Exists(Path.Combine(folder, "git.exe")))
            .SelectMany(folder => new[] { Path.GetDirectoryName(folder), Path.GetDirectoryName(Path.GetDirectoryName(folder)) })
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git"));
        return roots
            .Where(root => !string.IsNullOrEmpty(root))
            .Select(root => Path.Combine(root!, "usr", "bin", "bash.exe"))
            .FirstOrDefault(File.Exists);
    }

    private static string? FindOnPath(string fileName) =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.Combine(folder, fileName))
            .FirstOrDefault(File.Exists);

    private static string ToShellPath(string path) => OperatingSystem.IsWindows() ? path.Replace('\\', '/') : path;

    internal sealed record Run(int ExitCode, string Output, string Error, IReadOnlyList<IReadOnlyList<string>> AzCalls);
}
