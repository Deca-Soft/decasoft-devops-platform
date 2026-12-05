using Microsoft.Identity.Client;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

internal sealed class MsalHttpClientFactory(IHttpClientFactory httpClientFactory) : IMsalHttpClientFactory
{
    public const string HttpClientName = "msal";

    public HttpClient GetHttpClient() => httpClientFactory.CreateClient(HttpClientName);
}
