using System.Collections.Concurrent;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

/// <summary>The web host's backchannel: calls to the local provider go through, any other host is recorded and refused. Linked into the functional tests.</summary>
internal sealed class ProviderOnlyHandler(Uri root, ConcurrentQueue<Uri?> refusedCalls, ConcurrentQueue<Uri> providerCalls) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is { } uri && uri.Authority == root.Authority)
        {
            providerCalls.Enqueue(uri);
            return base.SendAsync(request, cancellationToken);
        }

        refusedCalls.Enqueue(request.RequestUri);
        throw new HttpRequestException($"The web host called {request.RequestUri} instead of the local provider.");
    }
}
