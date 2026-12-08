using System.Globalization;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Blueprints;

namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

/// <summary>A confirmation, or a decision that needs a reason, shown in <see cref="RequestDialog"/>.</summary>
public sealed class RequestDialogForm
{
    public const int ReasonMaxLength = ChangeRequestApprovals.ReasonMaxLength;

    public required string Title { get; init; }

    public required string Message { get; init; }

    /// <summary>Null for a dialog without a reason field.</summary>
    public string? ReasonLabel { get; init; }

    /// <summary>Runs the command with the reason typed; returns the message to show, or null once it is done.</summary>
    public required Func<string?, Task<string?>> SaveAsync { get; init; }

    public string? Reason { get; set; }

    public string? ReasonError { get; private set; }

    public string? Error { get; set; }

    public bool Validate()
    {
        ReasonError = ReasonLabel is not null && string.IsNullOrWhiteSpace(Reason) ? "Write a reason for the requester." : null;
        return ReasonError is null;
    }
}

/// <summary>The values typed for a blueprint's fields, checked by the same rules the server applies before it saves.</summary>
public sealed class RequestFieldValues
{
    private static readonly TimeSpan RuleTimeout = TimeSpan.FromSeconds(1);

    private readonly Dictionary<string, string?> values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> errors = new(StringComparer.Ordinal);

    public RequestFieldValues(BlueprintDto blueprint, IReadOnlyDictionary<string, string?>? current = null, string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(blueprint);
        Blueprint = blueprint;
        foreach (var field in blueprint.Fields)
        {
            var value = current?.GetValueOrDefault(field.Name) ?? (field.IsInstance ? instanceName : null) ?? (field.Choices is { Count: > 0 } choices ? choices[0] : null)
                ?? (field.IsAddressList ? string.Empty : null);
            values[field.Name] = value;
        }
    }

    public BlueprintDto Blueprint { get; }

    public string? this[string name] => values.GetValueOrDefault(name);

    public string? Error(string name) => errors.GetValueOrDefault(name);

    public string? InstanceName => Blueprint.Fields.FirstOrDefault(candidate => candidate.IsInstance) is { } instance ? values.GetValueOrDefault(instance.Name) : null;

    public IReadOnlyDictionary<string, string?> Values => values;

    public void Set(string name, string? value)
    {
        values[name] = value;
        errors.Remove(name);
    }

    public bool Validate()
    {
        errors.Clear();
        foreach (var field in Blueprint.Fields)
        {
            if (Check(field, values.GetValueOrDefault(field.Name)) is { } error)
            {
                errors[field.Name] = error;
            }
        }

        return errors.Count == 0;
    }

    public static string Label(BlueprintFieldDto field)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (string.Equals(field.Name, "sku", StringComparison.Ordinal))
        {
            return "SKU";
        }

        var words = new System.Text.StringBuilder();
        foreach (var character in field.Name)
        {
            if (char.IsUpper(character) && words.Length > 0)
            {
                words.Append(' ').Append(char.ToLowerInvariant(character));
            }
            else
            {
                words.Append(words.Length == 0 ? char.ToUpperInvariant(character) : character);
            }
        }

        return words.ToString();
    }

    public static string Hint(BlueprintFieldDto field)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (field.Choices is not null)
        {
            return string.Empty;
        }

        if (field.IsAddressList)
        {
            return string.Create(CultureInfo.InvariantCulture, $"Up to {field.MaxAddresses} public IPv4 addresses separated by commas, with no spaces. Empty allows no address.");
        }

        var hint = string.Create(CultureInfo.InvariantCulture, $"{field.MinLength} to {field.MaxLength} characters: {Characters(field)}.");
        return field.PatternHint is null ? hint : $"{hint} {field.PatternHint}";
    }

    private static string Characters(BlueprintFieldDto field) => field.AllowedCharacters switch
    {
        BlueprintRegistry.LowerCaseLettersAndDigits => "lower-case letters and digits",
        BlueprintRegistry.LowerCaseLettersDigitsAndHyphens => "lower-case letters, digits and hyphens",
        BlueprintRegistry.LettersDigitsHyphensAndUnderscores => "letters, digits, hyphens and underscores",
        _ => $"the characters {field.AllowedCharacters}",
    };

    // Nothing is trimmed: a value is valid exactly as it will reach the template, as the server checks it.
    private static string? Check(BlueprintFieldDto field, string? value) =>
        field.Choices is { } choices
            ? value is not null && choices.Contains(value, StringComparer.Ordinal) ? null : "Pick a value from the list."
            : field.IsAddressList ? AddressProblem(field, value ?? string.Empty)
            : string.IsNullOrEmpty(value) ? "Fill in this field."
            : value.Any(character => !field.AllowedCharacters!.Contains(character, StringComparison.Ordinal)) ? $"Use {Characters(field)} only."
            : value.Length < field.MinLength || value.Length > field.MaxLength ? string.Create(CultureInfo.InvariantCulture, $"Use {field.MinLength} to {field.MaxLength} characters.")
            : field.Pattern is { } pattern && !Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant, RuleTimeout) ? field.PatternHint
            : null;

    private static string? AddressProblem(BlueprintFieldDto field, string value) => AddressListField.Problem(value, field.MaxAddresses) switch
    {
        null => null,
        BlueprintErrorCodes.TooManyAddresses => string.Create(CultureInfo.InvariantCulture, $"List at most {field.MaxAddresses} addresses."),
        BlueprintErrorCodes.AddressNotPublic => "Use public addresses only: private, loopback, reserved and 0.0.0.0 addresses are refused.",
        BlueprintErrorCodes.AddressRepeated => "List each address once.",
        _ => "Use single IPv4 addresses such as 20.42.1.7, separated by commas, with no spaces or ranges.",
    };
}
