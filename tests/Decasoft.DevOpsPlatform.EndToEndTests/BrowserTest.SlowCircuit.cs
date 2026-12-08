using System.Diagnostics;
using System.Threading.Channels;
using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

// A slow connection to the circuit (DOP-181): what the server draws reaches the browser late, while keys go out at once.
public abstract partial class BrowserTest
{
    /// <summary>
    /// Under the 250 ms of sustained UI latency Microsoft names as the limit for Blazor Server
    /// (https://learn.microsoft.com/aspnet/core/blazor/host-and-deploy/server/?view=aspnetcore-10.0#measure-network-latency).
    /// </summary>
    internal static readonly TimeSpan ServerFrameDelay = TimeSpan.FromMilliseconds(200);

    /// <summary>Well under <see cref="ServerFrameDelay"/>, so several keys go out before the answer to the first one arrives.</summary>
    internal const float KeyGapMilliseconds = 50;

    /// <summary>The Projects page reloaded over a circuit whose server-to-browser frames each arrive <see cref="ServerFrameDelay"/> late.</summary>
    internal async Task<(IPage Page, DelayedCircuit Circuit)> OpenProjectsOverASlowCircuitAsync()
    {
        var page = await OpenScreenAsync(Screen.Projects, DesktopWidth);
        var circuit = new DelayedCircuit(ServerFrameDelay);
        await page.RouteWebSocketAsync(url => new Uri(url).AbsolutePath.StartsWith("/_blazor", StringComparison.Ordinal), circuit.Route);
        await page.ReloadAsync();
        await Expect(page.GetByTestId(TestIds.ProjectCard)).ToHaveCountAsync(2);
        return (page, circuit);
    }
}

/// <summary>Holds each frame the server sends on the circuit's socket for a fixed time, in order; the browser's frames pass at once.</summary>
internal sealed class DelayedCircuit(TimeSpan delay)
{
    private int _connections;
    private int _delayed;

    public int Connections => Volatile.Read(ref _connections);

    public int DelayedFrames => Volatile.Read(ref _delayed);

    public void Route(IWebSocketRoute browser)
    {
        Interlocked.Increment(ref _connections);
        var server = browser.ConnectToServer();
        var frames = Channel.CreateUnbounded<(long Received, byte[]? Binary, string? Text)>(new() { SingleReader = true });
        WebSocketRouteCloseOptions? closed = null;
        server.OnMessage(frame =>
        {
            Interlocked.Increment(ref _delayed);
            frames.Writer.TryWrite((Stopwatch.GetTimestamp(), frame.Binary, frame.Text));
        });
        server.OnClose((code, reason) =>
        {
            closed = new() { Code = code, Reason = reason };
            frames.Writer.TryComplete();
        });
        _ = Task.Run(async () =>
        {
            try
            {
                await ForwardAsync(browser, frames.Reader);
                if (closed is not null)
                {
                    await browser.CloseAsync(closed);
                }
            }
            catch (PlaywrightException)
            {
                // The page closed while frames were held; nothing is left to deliver them to.
            }
        });
    }

    // The server's close follows its last frame, so it waits behind the frames still held.
    private async Task ForwardAsync(IWebSocketRoute browser, ChannelReader<(long Received, byte[]? Binary, string? Text)> frames)
    {
        await foreach (var (received, binary, text) in frames.ReadAllAsync())
        {
            var wait = delay - Stopwatch.GetElapsedTime(received);
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait);
            }

            if (binary is not null)
            {
                browser.Send(binary);
            }
            else
            {
                browser.Send(text ?? string.Empty);
            }
        }
    }
}
