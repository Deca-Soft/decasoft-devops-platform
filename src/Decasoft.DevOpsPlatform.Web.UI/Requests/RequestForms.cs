using System.Globalization;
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
    private readonly Dictionary<string, string?> values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> errors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> notes = new(StringComparer.Ordinal);

    public RequestFieldValues(BlueprintDto blueprint, IReadOnlyDictionary<string, string?>? current = null, string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(blueprint);
        Blueprint = blueprint;
        foreach (var field in blueprint.Fields)
        {
            var value = current?.GetValueOrDefault(field.Name) ?? (field.IsInstance ? instanceName : null) ?? (field.Choices is { Count: > 0 } choices ? choices[0] : null);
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

        return string.Create(CultureInfo.InvariantCulture, $"{field.MinLength} to {field.MaxLength} characters: {Characters(field)}.");
    }

    private static string Characters(BlueprintFieldDto field) =>
        string.Equals(field.AllowedCharacters, BlueprintRegistry.LowerCaseLettersAndDigits, StringComparison.Ordinal)
            ? "lower-case letters and digits"
            : $"the characters {field.AllowedCharacters}";

    // Nothing is trimmed: a value is valid exactly as it will reach the template, as the server checks it.
    private static string? Check(BlueprintFieldDto field, string? value) =>
        field.Choices is { } choices
            ? value is not null && choices.Contains(value, StringComparer.Ordinal) ? null : "Pick a value from the list."
            : string.IsNullOrEmpty(value) ? "Fill in this field."
            : value.Any(character => !field.AllowedCharacters!.Contains(character, StringComparison.Ordinal)) ? $"Use {Characters(field)} only."
            : value.Length < field.MinLength || value.Length > field.MaxLength ? string.Create(CultureInfo.InvariantCulture, $"Use {field.MinLength} to {field.MaxLength} characters.")
            : null;
}
