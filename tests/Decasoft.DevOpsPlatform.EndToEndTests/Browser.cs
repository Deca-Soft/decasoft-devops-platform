using Microsoft.Playwright;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

/// <summary>One Chromium for the whole run, launched by the first test that needs it; each test gets its own context.</summary>
[TestClass]
public sealed class Browser
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static IPlaywright? s_playwright;
    private static IBrowser? s_browser;

    internal static async Task<IBrowser> GetAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (s_browser is null)
            {
                s_playwright = await Playwright.CreateAsync();
                s_browser = await s_playwright.Chromium.LaunchAsync();
            }

            return s_browser;
        }
        finally
        {
            Gate.Release();
        }
    }

    [AssemblyCleanup]
    public static async Task CloseAsync()
    {
        if (s_browser is not null)
        {
            await s_browser.DisposeAsync();
        }

        s_playwright?.Dispose();
    }
}
