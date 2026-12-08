using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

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
        var circuit = await SlowDownCircuitAsync(page);
        await Expect(page.GetByTestId(TestIds.ProjectCard)).ToHaveCountAsync(2);
        circuit.AssertCountsRenders();
        return (page, circuit);
    }

    /// <summary>Reloads the page over a circuit whose server-to-browser frames each arrive <see cref="ServerFrameDelay"/> late.</summary>
    internal static async Task<DelayedCircuit> SlowDownCircuitAsync(IPage page)
    {
        var circuit = new DelayedCircuit(ServerFrameDelay);
        await page.RouteWebSocketAsync(url => new Uri(url).AbsolutePath.StartsWith("/_blazor", StringComparison.Ordinal), circuit.Route);
        await page.ReloadAsync();
        return circuit;
    }

    internal static async Task WaitForAsync(Func<bool> condition, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.IsLessThan(until, DateTime.UtcNow, $"Waited 10 s for {what}.");
            await Task.Delay(10);
        }
    }
}

/// <summary>
/// Holds each frame the server sends on the circuit's socket for a fixed time, in order, and longer while a test holds them;
/// the browser's frames pass at once. Counts the render batches the server sends and the ones the browser says it applied.
/// </summary>
internal sealed class DelayedCircuit(TimeSpan delay)
{
    private static readonly byte[] RenderBatch = Encoding.ASCII.GetBytes("JS.RenderBatch");
    private static readonly byte[] RenderCompleted = Encoding.ASCII.GetBytes("OnRenderCompleted");
    private static readonly byte[] JsCall = Encoding.ASCII.GetBytes("JS.BeginInvokeJS");
    private static readonly byte[] JsAnswer = Encoding.ASCII.GetBytes("EndInvokeJSFromDotNet");

    private readonly Lock _lock = new();
    private readonly List<long> _batchFrames = [];
    private long _received;
    private long _passThrough = long.MaxValue;
    private int _connections;
    private int _applied;
    private int _jsCalls;
    private int _jsAnswers;
    private byte[]? _holdFrom;
    private bool _heldFromMarker;

    public int Connections => Volatile.Read(ref _connections);

    public int DelayedFrames
    {
        get
        {
            lock (_lock)
            {
                return (int)_received;
            }
        }
    }

    public int RenderBatchesSent
    {
        get
        {
            lock (_lock)
            {
                return _batchFrames.Count;
            }
        }
    }

    public int RenderBatchesApplied => Volatile.Read(ref _applied);

    /// <summary>A frame carrying the marker given to <see cref="HoldFrom"/> came, and the hold began there.</summary>
    public bool HeldFromMarker
    {
        get
        {
            lock (_lock)
            {
                return _heldFromMarker;
            }
        }
    }

    /// <summary>From now on the server's frames wait, after their delay, until a release lets them through.</summary>
    public void Hold()
    {
        lock (_lock)
        {
            _passThrough = _received;
        }
    }

    /// <summary>The first server frame that carries <paramref name="marker"/>, and every frame after it, wait until a release.</summary>
    public void HoldFrom(string marker)
    {
        lock (_lock)
        {
            _holdFrom = Encoding.ASCII.GetBytes(marker);
        }
    }

    /// <summary>Lets the server's frames through up to the one carrying render batch number <paramref name="batch"/>, counted from 1.</summary>
    public void ReleaseThroughBatch(int batch)
    {
        lock (_lock)
        {
            _passThrough = Math.Max(_passThrough, _batchFrames[batch - 1]);
        }
    }

    public void ReleaseAll()
    {
        lock (_lock)
        {
            _passThrough = long.MaxValue;
        }
    }

    /// <summary>
    /// Waits for the render batches the server sends after batch number <paramref name="sent"/>: at least one, then none for
    /// 300 ms. While frames are held the server can't wait on the browser, so one event's batches come in one burst.
    /// </summary>
    /// <returns>The number of the last batch of the burst.</returns>
    public async Task<int> RendersAfterAsync(int sent)
    {
        await BrowserTest.WaitForAsync(() => RenderBatchesSent > sent, "a render batch");
        var seen = RenderBatchesSent;
        while (true)
        {
            await Task.Delay(300);
            var now = RenderBatchesSent;
            if (now == seen)
            {
                return now;
            }

            seen = now;
        }
    }

    /// <summary>Every render batch is applied and every JavaScript call answered, and nothing new came for 500 ms.</summary>
    public async Task QuietAsync()
    {
        AssertCountsRenders();
        Assert.IsGreaterThan(0, Volatile.Read(ref _jsCalls), $"No JavaScript call was counted on the circuit: is {Encoding.ASCII.GetString(JsCall)} still what the server sends?");
        var seen = (-1, -1);
        while (true)
        {
            await BrowserTest.WaitForAsync(
                () => RenderBatchesApplied >= RenderBatchesSent && Volatile.Read(ref _jsAnswers) >= Volatile.Read(ref _jsCalls),
                "the browser to apply every render batch and answer every JavaScript call");
            var now = (RenderBatchesSent, Volatile.Read(ref _jsCalls));
            if (now == seen)
            {
                return;
            }

            seen = now;
            await Task.Delay(500);
        }
    }

    /// <summary>The browser has applied every render batch the server sent.</summary>
    public Task SettleAsync()
    {
        AssertCountsRenders();
        return BrowserTest.WaitForAsync(() => RenderBatchesApplied >= RenderBatchesSent, "the browser to apply every render batch");
    }

    /// <summary>Called once the page has rendered over the circuit: a marker that no longer matches would let every wait pass at once.</summary>
    public void AssertCountsRenders() =>
        Assert.IsGreaterThan(0, RenderBatchesSent, $"No render batch was counted on the circuit: is {Encoding.ASCII.GetString(RenderBatch)} still what the server sends?");

    public void Route(IWebSocketRoute browser)
    {
        Interlocked.Increment(ref _connections);
        var server = browser.ConnectToServer();
        var frames = Channel.CreateUnbounded<(long Number, long Received, byte[]? Binary, string? Text)>(new() { SingleReader = true });
        WebSocketRouteCloseOptions? closed = null;
        browser.OnMessage(frame =>
        {
            Interlocked.Add(ref _applied, Count(frame, RenderCompleted));
            Interlocked.Add(ref _jsAnswers, Count(frame, JsAnswer));
            Send(server, frame.Binary, frame.Text);
        });
        server.OnMessage(frame =>
        {
            long number;
            lock (_lock)
            {
                number = ++_received;
                if (_holdFrom is not null && Count(frame, _holdFrom) > 0)
                {
                    _passThrough = Math.Min(_passThrough, number - 1);
                    _holdFrom = null;
                    _heldFromMarker = true;
                }

                for (var i = Count(frame, RenderBatch); i > 0; i--)
                {
                    _batchFrames.Add(number);
                }
            }

            Interlocked.Add(ref _jsCalls, Count(frame, JsCall));
            frames.Writer.TryWrite((number, Stopwatch.GetTimestamp(), frame.Binary, frame.Text));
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
    private async Task ForwardAsync(IWebSocketRoute browser, ChannelReader<(long Number, long Received, byte[]? Binary, string? Text)> frames)
    {
        await foreach (var (number, received, binary, text) in frames.ReadAllAsync())
        {
            var wait = delay - Stopwatch.GetElapsedTime(received);
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait);
            }

            while (!Passes(number))
            {
                await Task.Delay(5);
            }

            Send(browser, binary, text);
        }
    }

    private bool Passes(long number)
    {
        lock (_lock)
        {
            return number <= _passThrough;
        }
    }

    private static void Send(IWebSocketRoute to, byte[]? binary, string? text)
    {
        if (binary is not null)
        {
            to.Send(binary);
        }
        else
        {
            to.Send(text ?? string.Empty);
        }
    }

    private static int Count(IWebSocketFrame frame, byte[] name)
    {
        if (frame.Text is { } text)
        {
            return Occurrences(Encoding.UTF8.GetBytes(text), name);
        }

        return frame.Binary is { } binary ? Occurrences(binary, name) : 0;
    }

    private static int Occurrences(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> name)
    {
        var count = 0;
        for (var at = frame.IndexOf(name); at >= 0; at = frame.IndexOf(name))
        {
            count++;
            frame = frame[(at + name.Length)..];
        }

        return count;
    }
}
