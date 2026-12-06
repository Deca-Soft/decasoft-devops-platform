using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Decasoft.DevOpsPlatform.Application.Secrets;

/// <summary>Configured canary values, held only as HMACs under a key made for this set (docs/23 §9).</summary>
public sealed class CanarySet
{
    public const int MinimumLength = 16;
    public const int MaximumLength = 256;

    /// <summary>The search costs one pass over the text per distinct length.</summary>
    public const int MaximumDistinctLengths = 16;

    private const int PrefilterBits = 16;
    private const int CharactersPerClockRead = 4096;

    private readonly byte[] _key;
    private readonly ulong _base;
    private readonly Dictionary<int, Length> _lengths;

    private CanarySet(byte[] key, ulong hashBase, Dictionary<int, Length> lengths)
    {
        _key = key;
        _base = hashBase;
        _lengths = lengths;
    }

    public static CanarySet None { get; } = new([], 0, []);

    /// <exception cref="ArgumentException">
    /// A canary is outside <see cref="MinimumLength"/> and <see cref="MaximumLength"/> or holds anything but printable ASCII
    /// without spaces, or the canaries have more than <see cref="MaximumDistinctLengths"/> lengths.
    /// </exception>
    public static CanarySet FromValues(IEnumerable<string> canaries)
    {
        ArgumentNullException.ThrowIfNull(canaries);

        var key = RandomNumberGenerator.GetBytes(32);
        var hashBase = BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(8)) | 1;
        var lengths = new Dictionary<int, Length>();

        foreach (var canary in canaries)
        {
            // The message never carries the value: an exception can reach a log.
            if (canary is null || canary.Length is < MinimumLength or > MaximumLength || !canary.All(character => character is > ' ' and <= '~'))
            {
                throw new ArgumentException(
                    $"Every canary must be {MinimumLength} to {MaximumLength} characters of printable ASCII with no space.",
                    nameof(canaries));
            }

            if (!lengths.TryGetValue(canary.Length, out var length))
            {
                if (lengths.Count == MaximumDistinctLengths)
                {
                    throw new ArgumentException($"Canaries may have at most {MaximumDistinctLengths} distinct lengths.", nameof(canaries));
                }

                length = new Length(Power(hashBase, canary.Length - 1));
                lengths.Add(canary.Length, length);
            }

            length.Digests.Add(Digest(key, canary));
            var hash = RollingHash(hashBase, canary);
            length.Prefilter[Bucket(hash) >> 6] |= 1UL << (int)(Bucket(hash) & 63);
        }

        return new CanarySet(key, hashBase, lengths);
    }

    /// <returns>False when <paramref name="outOfTime"/> stopped the search before the end of the text.</returns>
    internal bool Search(string text, Action<int, int> found, Func<bool> outOfTime)
    {
        foreach (var (length, digests) in _lengths)
        {
            if (text.Length < length)
            {
                continue;
            }

            var hash = 0UL;
            var lastSpace = -1;
            var nextAllowed = 0;
            for (var index = 0; index < text.Length; index++)
            {
                if (index % CharactersPerClockRead == CharactersPerClockRead - 1 && outOfTime())
                {
                    return false;
                }

                var character = text[index];
                if (char.IsWhiteSpace(character))
                {
                    lastSpace = index;
                }

                if (index >= length)
                {
                    hash = Subtract(hash, Multiply(text[index - length], digests.Power));
                }

                hash = Add(Multiply(hash, _base), character);

                var start = index - length + 1;
                if (start >= nextAllowed
                    && lastSpace < start
                    && (digests.Prefilter[Bucket(hash) >> 6] & (1UL << (int)(Bucket(hash) & 63))) != 0
                    && digests.Digests.Contains(Digest(_key, text.AsSpan(start, length))))
                {
                    found(start, length);
                    nextAllowed = index + 1;
                }
            }
        }

        return true;
    }

    private static UInt128 Digest(byte[] key, ReadOnlySpan<char> value)
    {
        Span<byte> hash = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(key, MemoryMarshal.AsBytes(value), hash);
        return BinaryPrimitives.ReadUInt128LittleEndian(hash);
    }

    private static ulong RollingHash(ulong hashBase, string value) =>
        value.Aggregate(0UL, (hash, character) => Add(Multiply(hash, hashBase), character));

    private static ulong Power(ulong hashBase, int exponent)
    {
        var result = 1UL;
        for (var step = 0; step < exponent; step++)
        {
            result = Multiply(result, hashBase);
        }

        return result;
    }

    private static ulong Bucket(ulong hash) => hash >> (64 - PrefilterBits);

    // Arithmetic wraps at 2^64: the hash only picks the windows worth an HMAC, and its base is secret, so a collision costs time, never a miss.
    private static ulong Multiply(ulong left, ulong right) => unchecked(left * right);

    private static ulong Add(ulong left, ulong right) => unchecked(left + right);

    private static ulong Subtract(ulong left, ulong right) => unchecked(left - right);

    private sealed class Length(ulong power)
    {
        public ulong Power { get; } = power;

        public ulong[] Prefilter { get; } = new ulong[(1 << PrefilterBits) / 64];

        public HashSet<UInt128> Digests { get; } = [];
    }
}
