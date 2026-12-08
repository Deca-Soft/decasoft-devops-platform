using System.Globalization;

namespace Decasoft.DevOpsPlatform.FunctionalTests;

internal static class Functional
{
    public const string EnabledVariable = "DEVOPSAPP_FUNCTIONAL_TESTS";

    public static bool IsEnabled => Environment.GetEnvironmentVariable(EnabledVariable) == "1";

    // Not TestContext.TestRunResultsDirectory: MSTest deletes that deployment folder after a green run.
    public static string RunDirectory { get; } = Path.Combine(
        AppContext.BaseDirectory, "functional-results", DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture));

    public static void RequireEnabled()
    {
        if (!IsEnabled)
        {
            Assert.Inconclusive($"Functional browser tests on SQL are off. Set {EnabledVariable}=1 to run them locally.");
        }
    }
}
