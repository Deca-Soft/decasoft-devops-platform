using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Decasoft.DevOpsPlatform.Application.Secrets;

/// <summary>
/// Configured canary values, held only as HMACs under a key made for this set (docs/23 §9), together with the forms a canary
/// takes when it is copied out: lower case, reversed, hex and base64, and its letters and digits alone.
/// </summary>
public sealed class CanarySet
{
    /// <summary>Counted in letters and digits, so the letters-and-digits form can be searched too.</summary>
    public const int MinimumLength = 16;

    public const int MaximumLength = 256;

    public const int MaximumDistinctLengths = 16;

    private const int Gram = MinimumLength;
    private const int PrefilterBits = 16;
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    private readonly byte[] _key;
    private readonly ulong _base;
    private readonly ulong _gramPower;
    private readonly Forms _written = new();
    private readonly Forms _skeleton = new();

    private CanarySet(byte[] key, ulong hashBase)
    {
        _key = key;
        _base = hashBase;
        _gramPower = Enumerable.Repeat(hashBase, Gram - 1).Aggregate(1UL, (power, factor) => unchecked(power * factor));
    }

    public static CanarySet None { get; } = new([], 1);

    /// <exception cref="ArgumentException">
    /// A canary is outside <see cref="MinimumLength"/> and <see cref="MaximumLength"/>, holds anything but printable ASCII
    /// without spaces, or the canaries have more than <see cref="MaximumDistinctLengths"/> lengths.
    /// </exception>
    public static CanarySet FromValues(IEnumerable<string> canaries)
    {
        ArgumentNullException.ThrowIfNull(canaries);

        var set = new CanarySet(RandomNumberGenerator.GetBytes(32), BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(8)) | 1);
        var lengths = new HashSet<int>();

        foreach (var canary in canaries)
        {
            // The message never carries the value: an exception can reach a log.
            if (canary is null
                || canary.Length > MaximumLength
                || !canary.All(character => character is > ' ' and <= '~')
                || canary.Count(char.IsAsciiLetterOrDigit) < MinimumLength)
            {
                throw new ArgumentException(
                    $"Every canary must be at most {MaximumLength} characters of printable ASCII with no space, {MinimumLength} of them letters or digits.",
                    nameof(canaries));
            }

            if (lengths.Add(canary.Length) && lengths.Count > MaximumDistinctLengths)
            {
                throw new ArgumentException($"Canaries may have at most {MaximumDistinctLengths} distinct lengths.", nameof(canaries));
            }

            set.AddForms(canary);
        }

        return set;
    }

    /// <summary>Finds every written form of every canary in <paramref name="text"/>.</summary>
    internal void Search(string text, Action<int, int> found) => Search(text, _written, found);

    /// <summary>Finds every canary in a text reduced to its lower-case letters and digits.</summary>
    internal void SearchSkeleton(ReadOnlySpan<char> projection, Action<int, int> found) => Search(projection, _skeleton, found);

    internal static bool IsSkeletonCharacter(char character) => char.IsAsciiLetterOrDigit(character);

    internal bool HasCanaries { get; private set; }

    private void AddForms(string canary)
    {
        HasCanaries = true;
        var bytes = Encoding.UTF8.GetBytes(canary);
        var hex = Convert.ToHexString(bytes);
        var skeleton = string.Concat(canary.Where(IsSkeletonCharacter)).ToLowerInvariant();

        var written = new[] { canary, canary.ToLowerInvariant(), canary.ToUpperInvariant(), Reversed(canary), hex, hex.ToLowerInvariant() }
            .Concat(Base64Forms(bytes))
            .Concat(Base64Forms(Encoding.Unicode.GetBytes(canary)))
            .Concat(Base32Forms(bytes));
        foreach (var form in written)
        {
            Add(_written, form);
        }

        foreach (var form in new[] { skeleton, Reversed(skeleton), hex.ToLowerInvariant() })
        {
            Add(_skeleton, form);
        }
    }

    // A base64 encoder reads three bytes at a time, so the canary's characters depend on where it starts: the characters
    // that only its own bytes decide are kept for each of the three starting places.
    private static IEnumerable<string> Base64Forms(byte[] bytes)
    {
        for (var offset = 0; offset < 3; offset++)
        {
            var padded = new byte[offset + bytes.Length];
            bytes.CopyTo(padded, offset);
            var encoded = Convert.ToBase64String(padded);
            var start = offset switch { 0 => 0, 1 => 2, _ => 3 };
            var stable = encoded[start..(4 * (padded.Length / 3))];
            yield return stable;
            yield return stable.Replace('+', '-').Replace('/', '_');
        }
    }

    // Base32 reads five bytes at a time: five starting places, each in upper and lower case.
    private static IEnumerable<string> Base32Forms(byte[] bytes)
    {
        for (var offset = 0; offset < 5; offset++)
        {
            var bits = (offset + bytes.Length) * 8;
            var encoded = new StringBuilder(bits / 5);
            for (var at = (offset * 8 + 4) / 5 * 5; at + 5 <= bits; at += 5)
            {
                var value = 0;
                for (var bit = 0; bit < 5; bit++)
                {
                    var index = at + bit - (offset * 8);
                    value = (value << 1) | ((bytes[index / 8] >> (7 - (index % 8))) & 1);
                }

                encoded.Append(Base32Alphabet[value]);
            }

            yield return encoded.ToString();
            yield return encoded.ToString().ToLowerInvariant();
        }
    }

    private void Add(Forms forms, string form)
    {
        var gram = form.AsSpan(0, Gram);
        var bucket = Bucket(Hash(gram));
        forms.Prefilter[bucket >> 6] |= 1UL << (int)(bucket & 63);
        var gramDigest = Digest(gram);
        if (!forms.ByGram.TryGetValue(gramDigest, out var whole))
        {
            whole = [];
            forms.ByGram.Add(gramDigest, whole);
        }

        whole.Add((form.Length, Digest(form)));
    }

    private void Search(ReadOnlySpan<char> text, Forms forms, Action<int, int> found)
    {
        if (forms.ByGram.Count == 0 || text.Length < Gram)
        {
            return;
        }

        var hash = 0UL;
        var (hashBase, gramPower, prefilter) = (_base, _gramPower, forms.Prefilter);
        for (var index = 0; index < text.Length; index++)
        {
            if (index >= Gram)
            {
                hash = unchecked(hash - (text[index - Gram] * gramPower));
            }

            hash = unchecked((hash * hashBase) + text[index]);

            var start = index - Gram + 1;
            if (start < 0)
            {
                continue;
            }

            var bucket = hash >> (64 - PrefilterBits);
            if ((prefilter[bucket >> 6] & (1UL << (int)(bucket & 63))) == 0
                || !forms.ByGram.TryGetValue(Digest(text.Slice(start, Gram)), out var whole))
            {
                continue;
            }

            foreach (var (length, digest) in whole)
            {
                if (start + length <= text.Length && Digest(text.Slice(start, length)) == digest)
                {
                    found(start, length);
                }
            }
        }
    }

    // Arithmetic wraps at 2^64: the hash only picks the windows worth an HMAC, and its base is secret, so a collision costs time, never a miss.
    private ulong Hash(ReadOnlySpan<char> gram)
    {
        var hash = 0UL;
        foreach (var character in gram)
        {
            hash = unchecked((hash * _base) + character);
        }

        return hash;
    }

    private UInt128 Digest(ReadOnlySpan<char> value)
    {
        Span<byte> hash = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(_key, MemoryMarshal.AsBytes(value), hash);
        return BinaryPrimitives.ReadUInt128LittleEndian(hash);
    }

    private static ulong Bucket(ulong hash) => hash >> (64 - PrefilterBits);

    private static string Reversed(string value)
    {
        var characters = value.ToCharArray();
        Array.Reverse(characters);
        return new string(characters);
    }

    private sealed class Forms
    {
        public ulong[] Prefilter { get; } = new ulong[(1 << PrefilterBits) / 64];

        public Dictionary<UInt128, List<(int Length, UInt128 Digest)>> ByGram { get; } = [];
    }
}
