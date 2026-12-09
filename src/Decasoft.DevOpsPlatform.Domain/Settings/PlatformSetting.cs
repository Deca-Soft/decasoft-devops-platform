using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Settings;

public static class SettingErrorCodes
{
    public const string VersionConflict = "settings.version_conflict";
    public const string CreationKeyRequired = "settings.creation_key_required";
    public const string CreationKeyInUse = "settings.creation_key_in_use";
    public const string ReasonRequired = "settings.reason_required";
    public const string ReasonTooLong = "settings.reason_too_long";
    public const string ReasonHoldsSecret = "settings.reason_holds_secret";
    public const string ReasonScanTooLong = "settings.reason_scan_too_long";
    public const string ReasonScanOutOfTime = "settings.reason_scan_out_of_time";
    public const string ValueTooLong = "settings.value_too_long";
    public const string ValueUnreadable = "settings.value_unreadable";

    public static DomainException Conflict() =>
        new(VersionConflict, DomainErrorKind.Conflict, "The setting changed after it was read.");
}

/// <summary>A save-time rule a setting's value broke: the field it names and the rule's stable code.</summary>
public sealed record SettingFieldError(string Field, string Code);

/// <summary>
/// One platform setting (docs/10 "The settings store"): its value as JSON in a temporal table, so every earlier value stays in
/// the history table. A setting with no row has its default in code, at version 0.
/// </summary>
public sealed partial class PlatformSetting
{
    public const int NameMaxLength = 64;

    public const int ValueMaxLength = 4000;

    private PlatformSetting()
    {
    }

    public int Id { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string ValueJson { get; private set; } = string.Empty;

    /// <summary>From the app's clock, like the operations it is compared with: the value applies to what is created from then on.</summary>
    public DateTimeOffset ChangedAtUtc { get; private set; }

    public int ChangedByUserId { get; private set; }

    public int Version { get; private set; }

    public static bool IsValidName(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= NameMaxLength && NamePattern().IsMatch(name);

    /// <param name="expectedVersion">0: the setting had no row when the Admin read it.</param>
    public static PlatformSetting Create(int expectedVersion, string name, string valueJson, int changedByUserId, DateTimeOffset nowUtc)
    {
        if (expectedVersion != 0)
        {
            throw SettingErrorCodes.Conflict();
        }

        if (!IsValidName(name))
        {
            throw new ArgumentException("A setting name is lower-case letters, digits, dots and underscores.", nameof(name));
        }

        var setting = new PlatformSetting { Name = name };
        setting.Apply(valueJson, changedByUserId, nowUtc);
        return setting;
    }

    public void Change(int expectedVersion, string valueJson, int changedByUserId, DateTimeOffset nowUtc)
    {
        if (expectedVersion != Version)
        {
            throw SettingErrorCodes.Conflict();
        }

        Apply(valueJson, changedByUserId, nowUtc);
    }

    private void Apply(string valueJson, int changedByUserId, DateTimeOffset nowUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(valueJson);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(changedByUserId);
        if (valueJson.Length > ValueMaxLength)
        {
            throw new DomainException(SettingErrorCodes.ValueTooLong, DomainErrorKind.Validation, $"A setting's value is at most {ValueMaxLength} characters of JSON.");
        }

        ValueJson = valueJson;
        ChangedByUserId = changedByUserId;
        ChangedAtUtc = nowUtc.ToUniversalTime();
        Version++;
    }

    [GeneratedRegex("^[a-z0-9_.]+$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}
