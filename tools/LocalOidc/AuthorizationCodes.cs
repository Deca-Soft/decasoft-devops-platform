using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Decasoft.DevOpsPlatform.Tools.LocalOidc;

internal sealed record IssuedCode(TestUser User, AuthorizationRequest Request, DateTimeOffset AuthenticatedAt, DateTimeOffset ExpiresAt);

internal sealed class AuthorizationCodes(TimeProvider time)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, IssuedCode> _codes = new(StringComparer.Ordinal);

    public string Issue(TestUser user, AuthorizationRequest request)
    {
        var now = time.GetUtcNow();
        foreach (var expired in _codes.Where(entry => entry.Value.ExpiresAt <= now).Select(entry => entry.Key).ToArray())
        {
            _codes.TryRemove(expired, out _);
        }

        var code = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        _codes[code] = new IssuedCode(user, request, now, now + Lifetime);
        return code;
    }

    public IssuedCode? Redeem(string? code) =>
        code is not null && _codes.TryRemove(code, out var issued) && issued.ExpiresAt > time.GetUtcNow() ? issued : null;
}
