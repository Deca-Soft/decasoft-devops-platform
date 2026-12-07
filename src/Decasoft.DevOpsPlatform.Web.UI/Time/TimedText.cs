using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace Decasoft.DevOpsPlatform.Web.UI.Time;

public sealed record TimedTextPart(string Text, DisplayTime? Time);

/// <summary>A line of text whose times keep their exact UTC time, built with <see cref="Of(ref TimedTextHandler)"/>.</summary>
public sealed class TimedText
{
    private TimedText(IReadOnlyList<TimedTextPart> parts)
    {
        Parts = parts;
        Plain = string.Concat(parts.Select(part => part.Text));
    }

    public IReadOnlyList<TimedTextPart> Parts { get; }

    public string Plain { get; }

    public static TimedText Of(ref TimedTextHandler text) => new(text.ToParts());

    public static TimedText FromText(string text) => new([new TimedTextPart(text, Time: null)]);

    public override string ToString() => Plain;
}

[InterpolatedStringHandler]
public ref struct TimedTextHandler
{
    private readonly List<TimedTextPart> parts;
    private readonly StringBuilder text;

    public TimedTextHandler(int literalLength, int formattedCount)
    {
        parts = new List<TimedTextPart>((formattedCount * 2) + 1);
        text = new StringBuilder(literalLength);
    }

    public readonly void AppendLiteral(string value) => text.Append(value);

    public readonly void AppendFormatted(DisplayTime time)
    {
        ArgumentNullException.ThrowIfNull(time);
        Flush();
        parts.Add(new TimedTextPart(time.Text, time));
    }

    public readonly void AppendFormatted<T>(T value) =>
        text.Append(value is IFormattable formattable ? formattable.ToString(null, CultureInfo.InvariantCulture) : value?.ToString());

    internal readonly IReadOnlyList<TimedTextPart> ToParts()
    {
        Flush();
        return parts;
    }

    private readonly void Flush()
    {
        if (text.Length > 0)
        {
            parts.Add(new TimedTextPart(text.ToString(), Time: null));
            text.Clear();
        }
    }
}
