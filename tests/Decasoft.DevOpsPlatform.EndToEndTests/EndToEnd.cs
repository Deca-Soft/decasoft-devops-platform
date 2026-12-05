using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

internal static class EndToEnd
{
    public const string EnabledVariable = "DEVOPSAPP_E2E_TESTS";
    public const string ApproveFromVariable = "DEVOPSAPP_E2E_APPROVE_FROM";

    public static bool IsEnabled => Environment.GetEnvironmentVariable(EnabledVariable) == "1";

    /// <summary>The folder of screenshots someone checked; the visual tests then copy them over the approved images.</summary>
    public static string? ApproveFrom => Environment.GetEnvironmentVariable(ApproveFromVariable) is { Length: > 0 } folder ? folder : null;

    public static void RequireEnabled()
    {
        if (!IsEnabled)
        {
            Assert.Inconclusive($"End-to-end browser tests are off. Set {EnabledVariable}=1 to run them locally.");
        }
    }

    // System fonts differ between operating systems, so each one has its own approved images.
    public static string PlatformName =>
        System.OperatingSystem.IsWindows() ? "windows"
        : System.OperatingSystem.IsMacOS() ? "macos"
        : RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "linux"
        : throw new PlatformNotSupportedException("No approved images for this operating system.");

    public static string BaselineDirectory => Path.Combine(ProjectDirectory(), "Baselines", PlatformName);

    // Not TestContext.TestRunResultsDirectory: MSTest deletes that deployment folder after a green run.
    public static string RunDirectory { get; } = Path.Combine(
        AppContext.BaseDirectory, "e2e-results", DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture));

    // Another process can take the port between this check and Kestrel's bind; the test then fails at start, it never passes wrongly.
    public static int FreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string ProjectDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Decasoft.DevOpsPlatform.slnx")))
        {
            directory = directory.Parent;
        }

        return directory is null
            ? throw new InvalidOperationException("The repository root (Decasoft.DevOpsPlatform.slnx) is not above the test output.")
            : Path.Combine(directory.FullName, "tests", "Decasoft.DevOpsPlatform.EndToEndTests");
    }
}
