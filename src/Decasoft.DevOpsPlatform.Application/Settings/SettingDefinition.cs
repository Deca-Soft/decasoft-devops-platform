using System.Text.Json;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Settings;

namespace Decasoft.DevOpsPlatform.Application.Settings;

/// <summary>
/// A setting's name, its default and the save-time rules a new value must meet. A setting with no row reads as its default, and
/// every value goes through the same store, history and audit (docs/10 "The settings store").
/// </summary>
public sealed class SettingDefinition<T>
    where T : notnull
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    private readonly Func<T, IReadOnlyList<SettingFieldError>> _validate;

    /// <param name="validate">The rules a value must meet to be saved; none when null.</param>
    internal SettingDefinition(string name, T defaultValue, Func<T, IReadOnlyList<SettingFieldError>>? validate = null)
    {
        if (!PlatformSetting.IsValidName(name))
        {
            throw new ArgumentException($"A setting name is 1 to {PlatformSetting.NameMaxLength} lower-case letters, digits, dots and underscores.", nameof(name));
        }

        ArgumentNullException.ThrowIfNull(defaultValue);
        Name = name;
        Default = defaultValue;
        _validate = validate ?? (_ => []);
    }

    public string Name { get; }

    public T Default { get; }

    public IReadOnlyList<SettingFieldError> Validate(T value) => _validate(value);

    internal static string ToJson(T value) => JsonSerializer.Serialize(value, Json);

    /// <exception cref="DomainException"><see cref="SettingErrorCodes.ValueUnreadable"/>: nothing acts on a value it can't read.</exception>
    internal static T FromJson(string valueJson)
    {
        T? value;
        try
        {
            value = JsonSerializer.Deserialize<T>(valueJson, Json);
        }
        catch (JsonException)
        {
            throw Unreadable();
        }

        return value ?? throw Unreadable();
    }

    private static DomainException Unreadable() =>
        new(SettingErrorCodes.ValueUnreadable, DomainErrorKind.Conflict, "A setting's stored value can't be read.");
}
