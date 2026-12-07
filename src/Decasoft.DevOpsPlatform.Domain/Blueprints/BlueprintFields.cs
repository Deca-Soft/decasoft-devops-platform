namespace Decasoft.DevOpsPlatform.Domain.Blueprints;

public static class BlueprintErrorCodes
{
    public const string ParameterMissing = "blueprints.parameter_missing";
    public const string ParameterUnknown = "blueprints.parameter_unknown";
    public const string ParameterLength = "blueprints.parameter_length";
    public const string ParameterCharacters = "blueprints.parameter_characters";
    public const string ParameterNotAllowed = "blueprints.parameter_not_allowed";
}

/// <summary>A template parameter the requester fills. Every kind is closed: a list of values, or a length range over a fixed character set.</summary>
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
    public TextField(string name, int minLength, int maxLength, string allowedCharacters, bool isSecuritySensitive)
        : base(name, isSecuritySensitive)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minLength, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, minLength);
        ArgumentException.ThrowIfNullOrEmpty(allowedCharacters);
        MinLength = minLength;
        MaxLength = maxLength;
        AllowedCharacters = allowedCharacters;
    }

    public int MinLength { get; }

    public int MaxLength { get; }

    public string AllowedCharacters { get; }

    // Nothing is trimmed or normalized: a value is valid exactly as it will reach the template, or refused.
    public override string? Check(string? value) =>
        value is null ? BlueprintErrorCodes.ParameterMissing
        : value.Any(character => !AllowedCharacters.Contains(character, StringComparison.Ordinal)) ? BlueprintErrorCodes.ParameterCharacters
        : value.Length < MinLength || value.Length > MaxLength ? BlueprintErrorCodes.ParameterLength
        : null;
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
