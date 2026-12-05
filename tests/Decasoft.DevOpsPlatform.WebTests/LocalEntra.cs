using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Decasoft.DevOpsPlatform.WebTests;

// Signs id_tokens shaped like Entra's v2 tokens with a local key, so the real OpenID Connect callback runs offline.
internal sealed class LocalEntra : IDisposable
{
    private readonly RSA _rsa = RSA.Create(2048);

    public LocalEntra() => SigningKey = new RsaSecurityKey(_rsa) { KeyId = "local-entra" };

    public static string Issuer => WebHostFactory.LoginHost + WebHostFactory.TenantId + "/v2.0";

    public SecurityKey SigningKey { get; }

    public string Nonce { get; set; } = string.Empty;

    public IReadOnlyList<string> Roles { get; set; } = [];

    public string Name { get; set; } = "Entra User";

    public string CreateIdToken() => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = Issuer,
        Audience = WebHostFactory.ClientId,
        IssuedAt = DateTime.UtcNow,
        NotBefore = DateTime.UtcNow.AddMinutes(-1),
        Expires = DateTime.UtcNow.AddHours(1),
        SigningCredentials = new SigningCredentials(SigningKey, SecurityAlgorithms.RsaSha256),
        Claims = new Dictionary<string, object>
        {
            ["ver"] = "2.0",
            ["tid"] = WebHostFactory.TenantId,
            ["oid"] = "00000000-0000-0000-0000-000000000003",
            ["sub"] = "local-entra-subject",
            ["name"] = Name,
            ["preferred_username"] = "entra.user@example.invalid",
            ["nonce"] = Nonce,
            ["roles"] = Roles.ToArray(),
        },
    });

    public void Dispose() => _rsa.Dispose();
}
