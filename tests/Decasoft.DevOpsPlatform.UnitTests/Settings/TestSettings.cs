using Decasoft.DevOpsPlatform.Application.Settings;
using Decasoft.DevOpsPlatform.Domain.Settings;

namespace Decasoft.DevOpsPlatform.UnitTests.Settings;

/// <summary>Settings that exist only to prove the store: no production setting is defined by DOP-206.</summary>
internal static class TestSettings
{
    public const int CeilingInCode = 100;
    public const string AboveCeiling = "test.above_ceiling";
    public const string BelowOne = "test.below_one";

    /// <summary>An on/off setting defined with only a name and a default, as DOP-170's platform execution will be.</summary>
    public static SettingDefinition<bool> Flag { get; } = new("test.flag", defaultValue: false);

    /// <summary>A number with save-time rules: at least 1 and at most its ceiling in code.</summary>
    public static SettingDefinition<int> Limit { get; } = new("test.limit", 10, value => value switch
    {
        > CeilingInCode => [new SettingFieldError("value", AboveCeiling)],
        < 1 => [new SettingFieldError("value", BelowOne)],
        _ => [],
    });
}
