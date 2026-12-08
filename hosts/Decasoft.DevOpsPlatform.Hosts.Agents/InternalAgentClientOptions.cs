using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Agents;

/// <summary>Where the Web host's Internal Agent API is, and which registration this host gets its Layer 1 token for (docs/23 §3).</summary>
internal sealed class InternalAgentClientOptions
{
    public const string SectionName = "InternalAgent";

    public Uri? WebBaseUrl { get; set; }

    /// <summary>The hosted registration's client ID: the managed identity asks for a token for it.</summary>
    public string? ClientId { get; set; }

    /// <summary>The development registration's client ID: on a developer's machine, Azure CLI asks for a token for it.</summary>
    public string? DevelopmentClientId { get; set; }

    public bool IsDevelopmentCaller => !string.IsNullOrEmpty(DevelopmentClientId);

    /// <summary>The one scope this host ever asks a token for (docs/23 §2).</summary>
    public string Scope => $"api://{(IsDevelopmentCaller ? DevelopmentClientId : ClientId)}/.default";
}

internal sealed class InternalAgentClientOptionsValidator(IHostEnvironment environment, IConfiguration configuration) : IValidateOptions<InternalAgentClientOptions>
{
    public ValidateOptionsResult Validate(string? name, InternalAgentClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        if (options.WebBaseUrl is not { IsAbsoluteUri: true } url || url.Scheme != Uri.UriSchemeHttps)
        {
            failures.Add("InternalAgent:WebBaseUrl must be the Web host's https address.");
        }

        if (options.IsDevelopmentCaller)
        {
            // A developer's Azure CLI token: only on their own machine.
            if (!environment.IsDevelopment() || !string.IsNullOrEmpty(configuration["WEBSITE_SITE_NAME"]))
            {
                failures.Add("InternalAgent:DevelopmentClientId is only for Development, never on App Service.");
            }

            if (!IsGuid(options.DevelopmentClientId))
            {
                failures.Add("InternalAgent:DevelopmentClientId must be the development registration's client ID, a GUID.");
            }
        }
        else if (!IsGuid(options.ClientId))
        {
            failures.Add("InternalAgent:ClientId must be the internal API registration's client ID, a GUID; on a developer's machine set InternalAgent:DevelopmentClientId instead.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static bool IsGuid(string? value) => Guid.TryParseExact(value, "D", out var guid) && guid != Guid.Empty;
}

/// <summary>The Layer 1 token: Azure CLI on a developer's machine, the managed identity anywhere else; cached until near expiry.</summary>
internal interface IInternalApiToken
{
    ValueTask<string> GetAsync(CancellationToken cancellationToken);
}

internal sealed class InternalApiToken(IOptions<InternalAgentClientOptions> options, TimeProvider time) : IInternalApiToken, IDisposable
{
    private static readonly TimeSpan RenewBefore = TimeSpan.FromMinutes(5);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TokenCredential _credential = options.Value.IsDevelopmentCaller ? new AzureCliCredential() : new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned);
    private AccessToken? _token;

    public async ValueTask<string> GetAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_token is not { } token || token.ExpiresOn - RenewBefore <= time.GetUtcNow())
            {
                token = await _credential.GetTokenAsync(new TokenRequestContext([options.Value.Scope]), cancellationToken).ConfigureAwait(false);
                _token = token;
            }

            return token.Token;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();
}
