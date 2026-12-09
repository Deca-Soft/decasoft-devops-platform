using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using global::Azure.Core;
using global::Azure.Identity;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Previews;

/// <summary>
/// How the preview job, or the platform's runs, sign in to Azure: each its own identity, never the inventory's (docs/16 V5), except
/// <see cref="AzureCli"/> in Development, where runs, previews' reads and the inventory may all be the developer.
/// </summary>
public enum PreviewCredentialKind
{
    /// <summary>
    /// Not configured: every call fails as the identity being unavailable. The web host allows it for the preview only in
    /// Development; the execution identity may stay unset anywhere, and Run is then refused before Azure.
    /// </summary>
    None,

    /// <summary>
    /// Local tests: a service principal such as <c>devopsapp-preview-test</c>, its certificate in <c>CurrentUser\My</c> with a private
    /// key that can't be exported (Windows).
    /// </summary>
    CertificateFromUserStore,

    /// <summary>In Azure: a user-assigned managed identity, chosen by client ID.</summary>
    ManagedIdentity,

    /// <summary>
    /// The developer's own <c>az login</c>, for the execution identity in Development only: the web host refuses it elsewhere and the
    /// preview refuses it always. Its tenant is required and pinned. In Azure the execution identity is set up as a managed identity.
    /// </summary>
    AzureCli,
}

/// <summary>An identity of its own for one kind of Azure call: the preview's reads and what-if, or a platform run's writes.</summary>
public abstract class WorkloadIdentityOptions
{
    public PreviewCredentialKind Credential { get; set; } = PreviewCredentialKind.None;

    /// <summary>
    /// Required for <see cref="PreviewCredentialKind.CertificateFromUserStore"/> and <see cref="PreviewCredentialKind.AzureCli"/>; a
    /// managed identity doesn't use it.
    /// </summary>
    public Guid TenantId { get; set; }

    /// <summary>Client ID of the service principal or managed identity; never the one <c>Azure:ClientId</c> names.</summary>
    public Guid ClientId { get; set; }

    /// <summary>Thumbprint of the certificate in <c>CurrentUser\My</c>. Not a secret: the private key never leaves the store.</summary>
    public string? CertificateThumbprint { get; set; }

    internal abstract string Section { get; }

    internal abstract string Name { get; }
}

public sealed class PreviewIdentityOptions : WorkloadIdentityOptions
{
    public const string SectionName = "Azure:Preview";

    public const string ServiceKey = "preview";

    internal override string Section => SectionName;

    internal override string Name => "preview";
}

/// <summary>Fails the host at start when the preview identity is incomplete, or is the inventory's identity.</summary>
internal sealed class PreviewIdentityOptionsValidator(IOptions<AzureAdapterOptions> adapter) : IValidateOptions<PreviewIdentityOptions>
{
    public ValidateOptionsResult Validate(string? name, PreviewIdentityOptions options) =>
        WorkloadIdentityRules.Validate(options, adapter.Value.ClientId, [], allowsAzureCli: false);
}

internal static class WorkloadIdentityRules
{
    /// <param name="otherIdentities">The client IDs of the platform's other identities, by their section, that this one must not be.</param>
    /// <param name="allowsAzureCli">Whether this identity may be the developer's <c>az login</c>; the host still limits it to Development.</param>
    public static ValidateOptionsResult Validate(
        WorkloadIdentityOptions options, Guid inventoryClientId, IReadOnlyList<(string Section, Guid ClientId)> otherIdentities, bool allowsAzureCli)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Credential == PreviewCredentialKind.None)
        {
            return ValidateOptionsResult.Success;
        }

        var section = options.Section;
        if (options.Credential == PreviewCredentialKind.AzureCli)
        {
            return allowsAzureCli
                ? AzureCli(options)
                : ValidateOptionsResult.Fail($"{section}:Credential AzureCli is only for the execution identity, in Development; the {options.Name} calls run under their own identity.");
        }

        var failures = new List<string>();
        if (!Enum.IsDefined(options.Credential))
        {
            failures.Add(allowsAzureCli
                ? $"{section}:Credential must be None, CertificateFromUserStore, ManagedIdentity or AzureCli."
                : $"{section}:Credential must be None, CertificateFromUserStore or ManagedIdentity.");
        }

        if (options.ClientId == Guid.Empty)
        {
            failures.Add($"{section}:ClientId is required.");
        }
        else if (inventoryClientId == options.ClientId)
        {
            // Whatever Azure:Credential says today: a client ID set there names the inventory's identity.
            failures.Add($"{section}:ClientId names the inventory's identity (Azure:ClientId); the {options.Name} calls run under their own identity.");
        }
        else
        {
            failures.AddRange(otherIdentities
                .Where(other => other.ClientId == options.ClientId)
                .Select(other => $"{section}:ClientId names the identity of {other.Section}; the {options.Name} calls run under their own identity."));
        }

        if (options.Credential == PreviewCredentialKind.CertificateFromUserStore)
        {
            if (options.TenantId == Guid.Empty)
            {
                failures.Add($"{section}:TenantId is required for CertificateFromUserStore.");
            }

            if (string.IsNullOrWhiteSpace(options.CertificateThumbprint))
            {
                failures.Add($"{section}:CertificateThumbprint is required for CertificateFromUserStore.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static ValidateOptionsResult AzureCli(WorkloadIdentityOptions options)
    {
        var section = options.Section;
        var failures = new List<string>();
        if (options.TenantId == Guid.Empty)
        {
            failures.Add($"{section}:TenantId is required for AzureCli.");
        }

        if (options.ClientId != Guid.Empty)
        {
            failures.Add($"{section}:ClientId is not used with AzureCli; remove it.");
        }

        if (!string.IsNullOrWhiteSpace(options.CertificateThumbprint))
        {
            failures.Add($"{section}:CertificateThumbprint is not used with AzureCli; remove it.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

internal static class PreviewCredentialFactory
{
    public static TokenCredential Create(WorkloadIdentityOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Credential switch
        {
            PreviewCredentialKind.CertificateFromUserStore => FromUserStore(options),
            PreviewCredentialKind.ManagedIdentity => new ManagedIdentityCredential(
                ManagedIdentityId.FromUserAssignedClientId(options.ClientId.ToString())),
            PreviewCredentialKind.AzureCli => new AzureCliCredential(new AzureCliCredentialOptions { TenantId = options.TenantId.ToString() }),
            _ => new UnavailableCredential($"The {options.Name} identity is not configured ({options.Section}:Credential)."),
        };
    }

    // A missing certificate fails each call as identity_unavailable instead of failing the host or the job's pass.
    private static TokenCredential FromUserStore(WorkloadIdentityOptions options)
    {
        X509Certificate2? certificate;
        try
        {
            certificate = AzureCredentialFactory.FindInUserStore(options.CertificateThumbprint!);
        }
        catch (CryptographicException)
        {
            certificate = null;
        }

        return certificate is null
            ? new UnavailableCredential($"The {options.Name} identity's certificate is not in CurrentUser\\My.")
            : new ClientCertificateCredential(options.TenantId.ToString(), options.ClientId.ToString(), certificate);
    }

    /// <summary>Fails each token request the way an unavailable credential does, so a call records the identity as unavailable.</summary>
    private sealed class UnavailableCredential(string reason) : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new CredentialUnavailableException(reason);

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new CredentialUnavailableException(reason);
    }
}
