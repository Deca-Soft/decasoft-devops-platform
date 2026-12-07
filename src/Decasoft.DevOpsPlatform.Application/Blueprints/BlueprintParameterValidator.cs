using Decasoft.DevOpsPlatform.Domain.Blueprints;

namespace Decasoft.DevOpsPlatform.Application.Blueprints;

/// <param name="Field">The field's name, or the unknown name as the caller sent it.</param>
public sealed record BlueprintParameterError(string Field, string Code);

/// <summary>The requester's values for a blueprint's fields, checked against its schema; every error at once.</summary>
public static class BlueprintParameterValidator
{
    public static IReadOnlyList<BlueprintParameterError> Validate(Blueprint blueprint, IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(blueprint);
        ArgumentNullException.ThrowIfNull(values);

        // Names compare by ordinal whatever comparer the caller's dictionary uses, so "AccountName" never fills accountName.
        var errors = new List<BlueprintParameterError>();
        foreach (var field in blueprint.Fields)
        {
            var value = values.FirstOrDefault(entry => string.Equals(entry.Key, field.Name, StringComparison.Ordinal)).Value;
            if (field.Check(value) is { } code)
            {
                errors.Add(new BlueprintParameterError(field.Name, code));
            }
        }

        foreach (var name in values.Keys)
        {
            if (!blueprint.Fields.Any(field => string.Equals(field.Name, name, StringComparison.Ordinal)))
            {
                errors.Add(new BlueprintParameterError(name, BlueprintErrorCodes.ParameterUnknown));
            }
        }

        return errors;
    }
}
