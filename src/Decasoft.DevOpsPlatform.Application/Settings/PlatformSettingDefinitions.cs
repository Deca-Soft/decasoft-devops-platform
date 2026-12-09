namespace Decasoft.DevOpsPlatform.Application.Settings;

/// <summary>The platform's settings, each one definition on the settings store (docs/10 "The settings store").</summary>
public static class PlatformSettingDefinitions
{
    /// <summary>
    /// Phase 3's kill switch (DOP-170): while it is off, no Run is offered and every Run is refused. Read at run time, so turning it
    /// off stops approved requests too; turning it on grants no Azure role by itself (docs/10 "When a change applies").
    /// </summary>
    public static SettingDefinition<bool> PlatformExecution { get; } = new("platform.execution", defaultValue: false);
}
