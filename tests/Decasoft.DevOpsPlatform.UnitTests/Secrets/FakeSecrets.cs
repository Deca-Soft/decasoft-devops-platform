using System.Security.Cryptography;
using System.Text;

namespace Decasoft.DevOpsPlatform.UnitTests.Secrets;

// Built at run time, so no sample sits in the source in a shape a push scanner would flag.
internal static class FakeSecrets
{
    public const string Alphanumeric = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
    public const string Base64 = Alphanumeric + "+/";
    public const string Base64Url = Alphanumeric + "-_";
    public const string LowerBase32 = "abcdefghijklmnopqrstuvwxyz234567";
    public const string UpperBase32 = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    public const string EntraSecretAlphabet = Alphanumeric + "_~.-";

    /// <summary>The same characters for the same seed on every run.</summary>
    public static string Chars(string alphabet, int count, string seed)
    {
        var text = new StringBuilder(count);
        for (var block = 0; text.Length < count; block++)
        {
            foreach (var value in SHA256.HashData(Encoding.UTF8.GetBytes($"{seed}:{block}")))
            {
                if (text.Length < count)
                {
                    text.Append(alphabet[value % alphabet.Length]);
                }
            }
        }

        return text.ToString();
    }

    public static string Canary(string seed) => "canary-" + Chars(Alphanumeric, 24, "canary:" + seed);

    /// <summary>A password of the kind people type: letters, digits and symbols.</summary>
    public static string Password(string seed) => "Xk9#" + Chars(Alphanumeric, 6, seed) + "$vL7!qR4@zT6wQ";
}

/// <summary>Every reading of the clock moves it on, as a slow scan would.</summary>
internal sealed class SteppingTimeProvider(TimeSpan step) : TimeProvider
{
    private long _ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Add(ref _ticks, step.Ticks);
}
