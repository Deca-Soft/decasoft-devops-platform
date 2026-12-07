using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Decasoft.DevOpsPlatform.Application.Deployments;

/// <summary>
/// RFC 8785, the JSON Canonicalization Scheme (https://www.rfc-editor.org/rfc/rfc8785): names sorted by UTF-16 code unit,
/// no whitespace, strings escaped as ECMAScript's JSON.stringify does and numbers written as its Number.toString does.
/// The BCL has no canonicalizer.
/// </summary>
internal static class CanonicalJson
{
    /// <exception cref="ArgumentException">Input outside I-JSON: a repeated name, a number a double can't hold, or a lone surrogate.</exception>
    public static string Serialize(JsonElement element)
    {
        var text = new StringBuilder();
        Write(element, text);
        return text.ToString();
    }

    /// <returns>Lower-case hex SHA-256 of the canonical text's UTF-8 bytes.</returns>
    public static string Sha256(JsonElement element) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Serialize(element))));

    private static void Write(JsonElement element, StringBuilder text)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var properties = element.EnumerateObject().Select(property => (Name: Text(() => property.Name), property.Value)).ToList();
                properties.Sort((left, right) => string.CompareOrdinal(left.Name, right.Name));
                text.Append('{');
                for (var index = 0; index < properties.Count; index++)
                {
                    if (index > 0)
                    {
                        if (string.Equals(properties[index - 1].Name, properties[index].Name, StringComparison.Ordinal))
                        {
                            throw new ArgumentException("A JSON object repeats a name.", nameof(element));
                        }

                        text.Append(',');
                    }

                    WriteString(properties[index].Name, text);
                    text.Append(':');
                    Write(properties[index].Value, text);
                }

                text.Append('}');
                break;
            case JsonValueKind.Array:
                text.Append('[');
                var first = true;
                foreach (var item in element.EnumerateArray())
                {
                    if (!first)
                    {
                        text.Append(',');
                    }

                    Write(item, text);
                    first = false;
                }

                text.Append(']');
                break;
            case JsonValueKind.String:
                WriteString(Text(element.GetString), text);
                break;
            case JsonValueKind.Number:
                text.Append(element.TryGetDouble(out var number) && double.IsFinite(number)
                    ? EcmaScriptNumber(number)
                    : throw new ArgumentException("A JSON number is outside what a double holds.", nameof(element)));
                break;
            case JsonValueKind.True:
                text.Append("true");
                break;
            case JsonValueKind.False:
                text.Append("false");
                break;
            case JsonValueKind.Null:
                text.Append("null");
                break;
            default:
                throw new ArgumentException("The JSON value has no kind.", nameof(element));
        }
    }

    // The reader throws InvalidOperationException for an escaped lone surrogate, which only shows when the text is read.
    private static string Text(Func<string?> read)
    {
        try
        {
            return read() ?? string.Empty;
        }
        catch (InvalidOperationException exception)
        {
            throw new ArgumentException("A JSON string holds a lone surrogate.", exception);
        }
    }

    private static void WriteString(string value, StringBuilder text)
    {
        text.Append('"');
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (char.IsHighSurrogate(character) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1]))
            {
                text.Append(character).Append(value[++index]);
                continue;
            }

            if (char.IsSurrogate(character))
            {
                throw new ArgumentException("A JSON string holds a lone surrogate.", nameof(value));
            }

            _ = character switch
            {
                '"' => text.Append("\\\""),
                '\\' => text.Append("\\\\"),
                '\b' => text.Append("\\b"),
                '\t' => text.Append("\\t"),
                '\n' => text.Append("\\n"),
                '\f' => text.Append("\\f"),
                '\r' => text.Append("\\r"),
                < ' ' => text.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture)),
                _ => text.Append(character),
            };
        }

        text.Append('"');
    }

    // ECMA-262 Number::toString over the shortest digits that round-trip, which "R" gives on .NET Core 3.0 and later.
    private static string EcmaScriptNumber(double value)
    {
        if (value == 0)
        {
            return "0";
        }

        var shortest = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture);
        var exponentAt = shortest.IndexOfAny(['E', 'e']);
        var mantissa = exponentAt < 0 ? shortest : shortest[..exponentAt];
        var exponent = exponentAt < 0 ? 0 : int.Parse(shortest[(exponentAt + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var pointAt = mantissa.IndexOf('.', StringComparison.Ordinal);
        var digits = mantissa.Replace(".", string.Empty, StringComparison.Ordinal);
        var point = (pointAt < 0 ? mantissa.Length : pointAt) + exponent;
        var leadingZeros = digits.Length - digits.TrimStart('0').Length;
        digits = digits.Trim('0');
        point -= leadingZeros;

        var k = digits.Length;
        var n = point;
        var sign = value < 0 ? "-" : string.Empty;
        string body;
        if (k <= n && n <= 21)
        {
            body = digits + new string('0', n - k);
        }
        else if (0 < n && n <= 21)
        {
            body = $"{digits[..n]}.{digits[n..]}";
        }
        else if (-6 < n && n <= 0)
        {
            body = $"0.{new string('0', -n)}{digits}";
        }
        else
        {
            var e = n - 1;
            var fraction = k == 1 ? string.Empty : $".{digits[1..]}";
            body = $"{digits[0]}{fraction}e{(e < 0 ? '-' : '+')}{Math.Abs(e).ToString(CultureInfo.InvariantCulture)}";
        }

        return sign + body;
    }
}
