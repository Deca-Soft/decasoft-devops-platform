using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Decasoft.DevOpsPlatform.Tools.LocalOidc;

/// <param name="SecondFactor">Whether the picker reported a second factor: the token's <c>amr</c> then holds <c>mfa</c>, as Entra ID's does.</param>
internal sealed record IssuedCode(TestUser User, AuthorizationRequest Request, DateTimeOffset AuthenticatedAt, DateTimeOffset ExpiresAt, bool SecondFactor);

internal sealed class AuthorizationCodes(TimeProvider time, [FromKeyedServices(AuthorizationCodes.AuthenticationClock)] TimeProvider authenticationTime)
{
    /// <summary>
    /// The clock a pick is stamped with as <c>auth_time</c>. A test rig whose web host runs on a fake clock gives the provider the
    /// same one, so a verification is as fresh to the host as it was here.
    /// </summary>
    public const string AuthenticationClock = "authentication";

    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, IssuedCode> _codes = new(StringComparer.Ordinal);

    public string Issue(TestUser user, AuthorizationRequest request, bool secondFactor)
    {
        var now = time.GetUtcNow();
        foreach (var expired in _codes.Where(entry => entry.Value.ExpiresAt <= now).Select(entry => entry.Key).ToArray())
        {
            _codes.TryRemove(expired, out _);
        }

        var code = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        _codes[code] = new IssuedCode(user, request, authenticationTime.GetUtcNow(), now + Lifetime, secondFactor);
        return code;
    }

    public IssuedCode? Redeem(string? code) =>
        code is not null && _codes.TryRemove(code, out var issued) && issued.ExpiresAt > time.GetUtcNow() ? issued : null;
}
