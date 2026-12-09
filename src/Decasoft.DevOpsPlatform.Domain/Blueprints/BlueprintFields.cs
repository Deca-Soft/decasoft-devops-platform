using System.Globalization;
using System.Text.RegularExpressions;

namespace Decasoft.DevOpsPlatform.Domain.Blueprints;

public static class BlueprintErrorCodes
{
    public const string ParameterMissing = "blueprints.parameter_missing";
    public const string ParameterUnknown = "blueprints.parameter_unknown";
    public const string ParameterLength = "blueprints.parameter_length";
    public const string ParameterCharacters = "blueprints.parameter_characters";
    public const string ParameterNotAllowed = "blueprints.parameter_not_allowed";
    public const string ParameterPattern = "blueprints.parameter_pattern";
    public const string AddressInvalid = "blueprints.address_invalid";
    public const string AddressNotPublic = "blueprints.address_not_public";
    public const string AddressRepeated = "blueprints.address_repeated";
    public const string TooManyAddresses = "blueprints.too_many_addresses";
}

/// <summary>
/// A template parameter the requester fills. Every kind is closed: a list of values; a length range over a fixed character set,
/// with a pattern where the set can't say it all; or a list of single public IPv4 addresses.
/// </summary>
public abstract class BlueprintField
{
    protected BlueprintField(string name, bool isSecuritySensitive)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        IsSecuritySensitive = isSecuritySensitive;
    }

    public string Name { get; }

    /// <summary>Network, public access, authentication, identity, roles, firewall or addresses: always a must-answer finding (docs/23 §4.4).</summary>
    public bool IsSecuritySensitive { get; }

    /// <returns>The <see cref="BlueprintErrorCodes"/> code of what is wrong, or null when the value is valid as given.</returns>
    public abstract string? Check(string? value);
}

public sealed class TextField : BlueprintField
{
    private static readonly TimeSpan RuleTimeout = TimeSpan.FromSeconds(1);

    private readonly Regex? rule;

    /// <param name="pattern">A rule the characters and length can't state, such as where a hyphen may stand; it needs <paramref name="patternHint"/>.</param>
    /// <param name="patternHint">The rule in words for the person filling the field.</param>
    public TextField(string name, int minLength, int maxLength, string allowedCharacters, bool isSecuritySensitive, string? pattern = null, string? patternHint = null)
        : base(name, isSecuritySensitive)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minLength, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, minLength);
        ArgumentException.ThrowIfNullOrEmpty(allowedCharacters);
        if (string.IsNullOrEmpty(pattern) != string.IsNullOrEmpty(patternHint))
        {
            throw new ArgumentException("A rule and its hint go together.", nameof(patternHint));
        }

        MinLength = minLength;
        MaxLength = maxLength;
        AllowedCharacters = allowedCharacters;
        Pattern = string.IsNullOrEmpty(pattern) ? null : pattern;
        PatternHint = Pattern is null ? null : patternHint;
        rule = Pattern is null ? null : new Regex(Pattern, RegexOptions.CultureInvariant, RuleTimeout);
    }

    public int MinLength { get; }

    public int MaxLength { get; }

    public string AllowedCharacters { get; }

    public string? Pattern { get; }

    public string? PatternHint { get; }

    // Nothing is trimmed or normalized: a value is valid exactly as it will reach the template, or refused.
    public override string? Check(string? value) =>
        value is null ? BlueprintErrorCodes.ParameterMissing
        : value.Any(character => !AllowedCharacters.Contains(character, StringComparison.Ordinal)) ? BlueprintErrorCodes.ParameterCharacters
        : value.Length < MinLength || value.Length > MaxLength ? BlueprintErrorCodes.ParameterLength
        : rule is not null && !rule.IsMatch(value) ? BlueprintErrorCodes.ParameterPattern
        : null;
}

/// <summary>
/// Single public IPv4 addresses separated by commas and nothing else, as <c>az webapp show --query possibleOutboundIpAddresses</c>
/// prints them; empty allows no address. The template takes them as an array, one network rule each.
/// </summary>
public sealed partial class AddressListField : BlueprintField
{
    public const char Separator = ',';
    public const string AllowedCharacters = "0123456789.,";

    // Never a client on the internet (RFC 6890 special-purpose blocks); 0.0.0.0 is also SQL's "Allow Azure services" rule.
    private static readonly (uint Network, int Bits)[] NotPublic =
    [
        (0x00000000, 8), (0x0A000000, 8), (0x64400000, 10), (0x7F000000, 8), (0xA9FE0000, 16), (0xAC100000, 12),
        (0xC0000000, 24), (0xC0000200, 24), (0xC0A80000, 16), (0xC6120000, 15), (0xC6336400, 24), (0xCB007100, 24),
        (0xE0000000, 4), (0xF0000000, 4),
    ];

    public AddressListField(string name, int maxAddresses)
        : base(name, isSecuritySensitive: true)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAddresses, 1);
        MaxAddresses = maxAddresses;
    }

    public int MaxAddresses { get; }

    /// <summary>The longest valid text: every address at its longest, 15 characters, and the commas between them.</summary>
    public int MaxLength => (MaxAddresses * 16) - 1;

    public static IReadOnlyList<string> Split(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Length == 0 ? [] : value.Split(Separator);
    }

    public override string? Check(string? value) => value is null ? BlueprintErrorCodes.ParameterMissing : Problem(value, MaxAddresses);

    /// <returns>The <see cref="BlueprintErrorCodes"/> code of what is wrong with the list, or null when it is valid as given.</returns>
    public static string? Problem(string value, int maxAddresses)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Any(character => !AllowedCharacters.Contains(character, StringComparison.Ordinal)))
        {
            return BlueprintErrorCodes.ParameterCharacters;
        }

        var addresses = Split(value);
        if (addresses.Count > maxAddresses)
        {
            return BlueprintErrorCodes.TooManyAddresses;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var address in addresses)
        {
            if (!Ipv4().IsMatch(address))
            {
                return BlueprintErrorCodes.AddressInvalid;
            }

            if (!IsPublic(address))
            {
                return BlueprintErrorCodes.AddressNotPublic;
            }

            if (!seen.Add(address))
            {
                return BlueprintErrorCodes.AddressRepeated;
            }
        }

        return null;
    }

    private static bool IsPublic(string address)
    {
        var value = address.Split('.').Aggregate(0u, (total, part) => (total << 8) | uint.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture));
        return !NotPublic.Any(block => (value >> (32 - block.Bits)) == (block.Network >> (32 - block.Bits)));
    }

    [GeneratedRegex(@"\A(?:(?:25[0-5]|2[0-4][0-9]|1[0-9]{2}|[1-9]?[0-9])\.){3}(?:25[0-5]|2[0-4][0-9]|1[0-9]{2}|[1-9]?[0-9])\z", RegexOptions.CultureInvariant)]
    private static partial Regex Ipv4();
}

public sealed class ChoiceField : BlueprintField
{
    public ChoiceField(string name, IReadOnlyList<string> allowedValues, bool isSecuritySensitive)
        : base(name, isSecuritySensitive)
    {
        ArgumentNullException.ThrowIfNull(allowedValues);
        if (allowedValues.Count == 0 || allowedValues.Any(string.IsNullOrEmpty) || allowedValues.Distinct(StringComparer.Ordinal).Count() != allowedValues.Count)
        {
            throw new ArgumentException("A choice needs one or more distinct, non-empty values.", nameof(allowedValues));
        }

        AllowedValues = allowedValues;
    }

    public IReadOnlyList<string> AllowedValues { get; }

    public override string? Check(string? value) =>
        value is null ? BlueprintErrorCodes.ParameterMissing
        : AllowedValues.Contains(value, StringComparer.Ordinal) ? null
        : BlueprintErrorCodes.ParameterNotAllowed;
}

/// <summary>Template parameters the platform fills from its own data, never the requester; every template takes them and tags with them.</summary>
public static class PlatformParameters
{
    public const string ProjectKey = "projectKey";
    public const string EnvironmentName = "environmentName";
    public const string RequestId = "requestId";

    public static IReadOnlyList<string> Names { get; } = [ProjectKey, EnvironmentName, RequestId];
}
