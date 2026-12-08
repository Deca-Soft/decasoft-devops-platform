namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
public sealed class EndToEndRun
{
    [AssemblyCleanup]
    public static Task CloseBrowserAsync() => Browser.CloseAsync();
}
