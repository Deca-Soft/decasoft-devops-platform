using System.Runtime.ExceptionServices;
using Microsoft.Playwright;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

/// <summary>One Chromium per test run. Linked into the functional tests; each project closes it in its own assembly cleanup.</summary>
internal static class Browser
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static IPlaywright? s_playwright;
    private static IBrowser? s_browser;
    private static ExceptionDispatchInfo? s_launchFailure;

    public static async Task<IBrowser> GetAsync()
    {
        await Gate.WaitAsync();
        try
        {
            // Not retried: every test would start another Playwright driver and fail the same way (no Chromium, say).
            s_launchFailure?.Throw();
            if (s_browser is null)
            {
                IPlaywright? playwright = null;
                try
                {
                    playwright = await Playwright.CreateAsync();
                    s_browser = await playwright.Chromium.LaunchAsync();
                    s_playwright = playwright;
                }
                catch (Exception exception)
                {
                    playwright?.Dispose();
                    s_launchFailure = ExceptionDispatchInfo.Capture(exception);
                    throw;
                }
            }

            return s_browser;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task CloseAsync()
    {
        if (s_browser is not null)
        {
            await s_browser.DisposeAsync();
        }

        s_playwright?.Dispose();
    }
}
