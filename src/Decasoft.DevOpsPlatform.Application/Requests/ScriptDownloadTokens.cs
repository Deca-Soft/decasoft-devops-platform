using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <summary>
/// The tokens a prepared scripts download is fetched with: issued after the download's audit row committed, each for one
/// user, request, version and bundle hash, used once and only within <see cref="Lifetime"/>.
/// </summary>
public sealed class ScriptDownloadTokens(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<string, ScriptDownloadGrant> _grants = new(StringComparer.Ordinal);

    internal int Count => _grants.Count;

    internal string Issue(int userId, int changeRequestId, int versionNumber, string bundleHash)
    {
        var now = time.GetUtcNow();
        foreach (var held in _grants)
        {
            if (held.Value.ExpiresAtUtc <= now)
            {
                _grants.TryRemove(held);
            }
        }

        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        _grants[token] = new ScriptDownloadGrant(userId, changeRequestId, versionNumber, bundleHash, now + Lifetime);
        return token;
    }

    /// <returns>Null for a token never issued, already used, expired, or issued to another user or for another request.</returns>
    internal ScriptDownloadGrant? Redeem(string? token, int userId, int changeRequestId)
    {
        if (string.IsNullOrEmpty(token)
            || !_grants.TryGetValue(token, out var grant)
            || grant.UserId != userId
            || grant.ChangeRequestId != changeRequestId
            || !_grants.TryRemove(new KeyValuePair<string, ScriptDownloadGrant>(token, grant)))
        {
            return null;
        }

        return grant.ExpiresAtUtc > time.GetUtcNow() ? grant : null;
    }
}

internal sealed record ScriptDownloadGrant(int UserId, int ChangeRequestId, int VersionNumber, string BundleHash, DateTimeOffset ExpiresAtUtc);
