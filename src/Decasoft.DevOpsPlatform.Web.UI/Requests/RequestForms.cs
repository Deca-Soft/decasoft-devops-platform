using System.Globalization;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Blueprints;

namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

/// <summary>A confirmation, or a decision that needs a reason, shown in <see cref="RequestDialog"/>.</summary>
public sealed class RequestDialogForm
{
    public required string Title { get; init; }

    public required string Message { get; init; }

    /// <summary>Null for a dialog without a reason field.</summary>
    public string? ReasonLabel { get; init; }

    public int ReasonMaxLength { get; init; } = ChangeRequestApprovals.ReasonMaxLength;

    /// <summary>Who reads the reason, under its field.</summary>
    public string ReasonHint { get; init; } = "The requester sees this in the request's history.";

    public string ReasonMissing { get; init; } = "Write a reason for the requester.";

    /// <summary>Runs the command with the reason typed; returns the message to show, or null once it is done.</summary>
    public required Func<string?, Task<string?>> SaveAsync { get; init; }

    public string? Reason { get; set; }

    public string? ReasonError { get; private set; }

    public string? Error { get; set; }

    public bool Validate()
    {
        ReasonError = ReasonLabel is not null && string.IsNullOrWhiteSpace(Reason) ? ReasonMissing : null;
        return ReasonError is null;
    }
}

/// <summary>The values typed for a blueprint's fields, checked by the same rules the server applies before it saves.</summary>
public sealed partial class RequestFieldValues
{
    private static readonly TimeSpan RuleTimeout = TimeSpan.FromSeconds(1);

    private readonly Dictionary<string, string?> values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> errors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> notes = new(StringComparer.Ordinal);
    private readonly int? instanceMaxLength;

    /// <param name="instanceMaxLength">What the stack name leaves for the instance in the chosen project and environment.</param>
    public RequestFieldValues(BlueprintDto blueprint, IReadOnlyDictionary<string, string?>? current = null, string? instanceName = null, int? instanceMaxLength = null)
    {
        ArgumentNullException.ThrowIfNull(blueprint);
        Blueprint = blueprint;
        this.instanceMaxLength = instanceMaxLength;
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

    /// <summary>Not an error in what was typed: something about the value that couldn't be found out, such as whether Azure has the name.</summary>
    public string? Note(string name) => notes.GetValueOrDefault(name);

    public BlueprintFieldDto? InstanceField => Blueprint.Fields.FirstOrDefault(candidate => candidate.IsInstance);

    public string? InstanceName => InstanceField is { } instance ? values.GetValueOrDefault(instance.Name) : null;

    /// <summary>The instance name is typed in full by the field's own rules, so Azure can be asked about it.</summary>
    public bool InstanceNameIsWellFormed => InstanceField is { } instance && Check(instance, values.GetValueOrDefault(instance.Name)) is null;

    public IReadOnlyDictionary<string, string?> Values => values;

    public void Set(string name, string? value)
    {
        values[name] = value;
        errors.Remove(name);
        notes.Remove(name);
    }

    public void Refuse(string name, string error)
    {
        errors[name] = error;
        notes.Remove(name);
    }

    public void SetNote(string name, string note) => notes[name] = note;

    /// <summary>A later check found the value fine: an earlier refusal or note of that check no longer applies.</summary>
    public void Accept(string name)
    {
        errors.Remove(name);
        notes.Remove(name);
    }

    public bool Validate()
    {
        errors.Clear();
        foreach (var field in Blueprint.Fields)
        {
            var value = values.GetValueOrDefault(field.Name);
            if ((LongerThanItsRoom(field, value) ?? Check(field, value)) is { } error)
            {
                errors[field.Name] = error;
            }
        }

        return errors.Count == 0;
    }

    public static string Label(BlueprintFieldDto field)
    {
        ArgumentNullException.ThrowIfNull(field);
        var words = CamelCaseWord().Matches(field.Name).Select(match => match.Value.ToLowerInvariant() switch
        {
            "id" => "ID",
            "sku" => "SKU",
            "sql" => "SQL",
            var word => word.ToLowerInvariant(),
        });
        var label = string.Join(' ', words).Replace("sign in", "sign-in", StringComparison.Ordinal);
        return string.Concat(char.ToUpperInvariant(label[0]).ToString(), label[1..]);
    }

    public string HintFor(BlueprintFieldDto field) => Hint(field, MaxLengthOf(field));

    /// <param name="maxLength">The most characters that fit, when fewer than the field's own maximum.</param>
    public static string Hint(BlueprintFieldDto field, int? maxLength = null)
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

        var hint = string.Create(CultureInfo.InvariantCulture, $"{field.MinLength} to {Math.Min(field.MaxLength, maxLength ?? field.MaxLength)} characters: {Characters(field)}.");
        return field.PatternHint is null ? hint : $"{hint} {field.PatternHint}";
    }

    private static string Characters(BlueprintFieldDto field) => field.AllowedCharacters switch
    {
        BlueprintRegistry.LowerCaseLettersAndDigits => "lower-case letters and digits",
        BlueprintRegistry.LowerCaseLettersDigitsAndHyphens => "lower-case letters, digits and hyphens",
        BlueprintRegistry.LettersDigitsHyphensAndUnderscores => "letters, digits, hyphens and underscores",
        _ => $"the characters {field.AllowedCharacters}",
    };

    private int MaxLengthOf(BlueprintFieldDto field) =>
        field.IsInstance && instanceMaxLength is { } room ? Math.Min(field.MaxLength, room) : field.MaxLength;

    private string? LongerThanItsRoom(BlueprintFieldDto field, string? value) =>
        value is not null && value.Length > MaxLengthOf(field) && MaxLengthOf(field) < field.MaxLength
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"Use at most {MaxLengthOf(field)} characters here: the deployment stack's name also holds the project key, the environment and the blueprint.")
            : null;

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

    [GeneratedRegex("[A-Z]?[a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex CamelCaseWord();
}
