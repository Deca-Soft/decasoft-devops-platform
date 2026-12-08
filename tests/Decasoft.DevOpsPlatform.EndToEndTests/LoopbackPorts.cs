using System.Net;
using System.Net.Sockets;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

/// <summary>The loopback ports the test servers listen on. Linked into the functional tests.</summary>
internal static class LoopbackPorts
{
    private static readonly Lock UsedLock = new();
    private static readonly HashSet<int> Used = [];

    /// <summary>The web app and tools/LocalOidc as Sebs runs them by hand: a test server never takes them, even when the system offers one.</summary>
    public static IReadOnlySet<int> Reserved { get; } = new HashSet<int> { 7082, 7092, 7190 };

    // Another process can take the port between this check and Kestrel's bind; the test then fails at start, it never passes wrongly.
    // Never the same port twice in a run: IdentityModel caches each authority's issuer validator, with its HTTP client, process-wide.
    public static int Free() => Free(OfferedByTheSystem);

    /// <param name="offer">Asks for a port the system says is free.</param>
    internal static int Free(Func<int> offer)
    {
        ArgumentNullException.ThrowIfNull(offer);
        lock (UsedLock)
        {
            while (true)
            {
                var port = offer();
                if (!Reserved.Contains(port) && Used.Add(port))
                {
                    return port;
                }
            }
        }
    }

    private static int OfferedByTheSystem()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
