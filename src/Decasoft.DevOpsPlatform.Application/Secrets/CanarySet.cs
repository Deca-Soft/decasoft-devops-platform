using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Decasoft.DevOpsPlatform.Application.Secrets;

/// <summary>Configured canary values, held only as HMACs under a key made for this set (docs/23 §9).</summary>
public sealed class CanarySet
{
    public const int MinimumLength = 16;

    private readonly byte[] _key;
    private readonly Dictionary<int, HashSet<UInt128>> _digestsByLength;

    private CanarySet(byte[] key, Dictionary<int, HashSet<UInt128>> digestsByLength)
    {
        _key = key;
        _digestsByLength = digestsByLength;
    }

    public static CanarySet None { get; } = new([], []);

    internal IEnumerable<int> Lengths => _digestsByLength.Keys;

    /// <exception cref="ArgumentException">A canary is shorter than <see cref="MinimumLength"/>, or holds white space or a character the scan folds away.</exception>
    public static CanarySet FromValues(IEnumerable<string> canaries)
    {
        ArgumentNullException.ThrowIfNull(canaries);

        var key = RandomNumberGenerator.GetBytes(32);
        var digestsByLength = new Dictionary<int, HashSet<UInt128>>();

        foreach (var canary in canaries)
        {
            // The message never carries the value: an exception can reach a log.
            if (canary is null || canary.Length < MinimumLength || !canary.All(IsKeptAsWritten))
            {
                throw new ArgumentException(
                    $"Every canary must be at least {MinimumLength} characters, with no white space and no character the scan folds away.",
                    nameof(canaries));
            }

            if (!digestsByLength.TryGetValue(canary.Length, out var digests))
            {
                digests = [];
                digestsByLength.Add(canary.Length, digests);
            }

            digests.Add(Digest(key, canary));
        }

        return new CanarySet(key, digestsByLength);
    }

    internal bool Matches(ReadOnlySpan<char> window) =>
        _digestsByLength.TryGetValue(window.Length, out var digests) && digests.Contains(Digest(_key, window));

    private static UInt128 Digest(byte[] key, ReadOnlySpan<char> value)
    {
        Span<byte> hash = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(key, MemoryMarshal.AsBytes(value), hash);
        return BinaryPrimitives.ReadUInt128LittleEndian(hash);
    }

    // The scan reads folded text, so a canary holding a character folding changes could never match.
    private static bool IsKeptAsWritten(char character) =>
        !char.IsWhiteSpace(character)
        && !char.IsSurrogate(character)
        && CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.Format
        && ReadableText.Fold(character) == character;
}
