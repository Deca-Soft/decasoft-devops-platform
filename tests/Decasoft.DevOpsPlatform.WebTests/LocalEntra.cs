using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Decasoft.DevOpsPlatform.WebTests;

// Signs id_tokens shaped like Entra's v2 tokens with a local key, so the real OpenID Connect callback runs offline.
internal sealed class LocalEntra : IDisposable
{
    public const string DefaultObjectId = "00000000-0000-0000-0000-000000000003";
    public const string UserName = "entra.user@example.invalid";

    private readonly RSA _rsa = RSA.Create(2048);

    public LocalEntra() => SigningKey = new RsaSecurityKey(_rsa) { KeyId = "local-entra" };

    public static string Issuer => WebHostFactory.LoginHost + WebHostFactory.TenantId + "/v2.0";

    public SecurityKey SigningKey { get; }

    public IReadOnlyList<string> Roles { get; set; } = [];

    public string Name { get; set; } = "Entra User";

    /// <summary>Null leaves the claim out of the token.</summary>
    public string? ObjectId { get; set; } = DefaultObjectId;

    /// <summary>Claims a tenant's claims-mapping policy could add to the token.</summary>
    public IDictionary<string, object> ExtraClaims { get; } = new Dictionary<string, object>();

    public string Audience { get; set; } = WebHostFactory.ClientId;

    public string? LastIdToken { get; private set; }

    public string CreateIdToken(string nonce)
    {
        var claims = new Dictionary<string, object>
        {
            ["ver"] = "2.0",
            ["tid"] = WebHostFactory.TenantId,
            ["sub"] = "local-entra-subject",
            ["name"] = Name,
            ["preferred_username"] = UserName,
            ["nonce"] = nonce,
            ["roles"] = Roles.ToArray(),
        };
        if (ObjectId is not null)
        {
            claims["oid"] = ObjectId;
        }

        foreach (var (type, value) in ExtraClaims)
        {
            claims[type] = value;
        }

        return LastIdToken = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = Audience,
            IssuedAt = DateTime.UtcNow,
            NotBefore = DateTime.UtcNow.AddMinutes(-1),
            Expires = DateTime.UtcNow.AddHours(1),
            SigningCredentials = new SigningCredentials(SigningKey, SecurityAlgorithms.RsaSha256),
            Claims = claims,
        });
    }

    /// <summary>An access token with exactly these claims, signed with the same key as the id_tokens.</summary>
    public string CreateAccessToken(string issuer, string audience, IReadOnlyDictionary<string, object> claims) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            IssuedAt = DateTime.UtcNow,
            NotBefore = DateTime.UtcNow.AddMinutes(-1),
            Expires = DateTime.UtcNow.AddHours(1),
            SigningCredentials = new SigningCredentials(SigningKey, SecurityAlgorithms.RsaSha256),
            Claims = claims.ToDictionary(),
        });

    public void Dispose() => _rsa.Dispose();
}
