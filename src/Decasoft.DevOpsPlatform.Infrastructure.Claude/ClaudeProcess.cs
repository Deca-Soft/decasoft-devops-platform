using System.Diagnostics;
using System.Text;

namespace Decasoft.DevOpsPlatform.Infrastructure.Claude;

/// <param name="Environment">The whole environment the process gets; nothing else is inherited.</param>
public sealed record ClaudeProcessStart(string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory, IReadOnlyDictionary<string, string?> Environment);

/// <summary>A running CLI: its stdin, stdout and stderr as text, and a kill that ends it and every process it started.</summary>
public interface IClaudeProcess : IDisposable
{
    TextWriter Input { get; }

    TextReader Output { get; }

    TextReader Errors { get; }

    bool HasExited { get; }

    /// <summary>Kills the process tree; asynchronous, so a caller waits for the exit afterwards.</summary>
    void Kill();

    Task WaitForExitAsync(CancellationToken cancellationToken);
}

public interface IClaudeProcessLauncher
{
    IClaudeProcess Start(ClaudeProcessStart start);
}

/// <summary>Starts the unmodified <c>claude</c> executable, by absolute path, with no shell in between.</summary>
public sealed class ClaudeProcessLauncher : IClaudeProcessLauncher
{
    public IClaudeProcess Start(ClaudeProcessStart start)
    {
        ArgumentNullException.ThrowIfNull(start);
        var info = new ProcessStartInfo(start.Executable)
        {
            WorkingDirectory = start.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in start.Arguments)
        {
            info.ArgumentList.Add(argument);
        }

        info.Environment.Clear();
        foreach (var (key, value) in start.Environment)
        {
            info.Environment[key] = value;
        }

        var process = Process.Start(info) ?? throw new InvalidOperationException("The claude CLI did not start.");
        return new Running(process);
    }

    /// <summary>The first <c>claude</c> executable on <c>PATH</c>; never one in the working directory.</summary>
    public static string? FindOnPath(string? path)
    {
        var name = OperatingSystem.IsWindows() ? "claude.exe" : "claude";
        return (path ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(Path.IsPathFullyQualified)
            .Select(folder => Path.Combine(folder, name))
            .FirstOrDefault(File.Exists);
    }

    private sealed class Running(Process process) : IClaudeProcess
    {
        public TextWriter Input => process.StandardInput;

        public TextReader Output => process.StandardOutput;

        public TextReader Errors => process.StandardError;

        public bool HasExited => process.HasExited;

        public void Kill()
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // It had already exited.
            }
        }

        public Task WaitForExitAsync(CancellationToken cancellationToken) => process.WaitForExitAsync(cancellationToken);

        public void Dispose() => process.Dispose();
    }
}
