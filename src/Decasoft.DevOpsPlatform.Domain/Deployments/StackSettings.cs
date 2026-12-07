using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Deployments;

public static class DeploymentErrorCodes
{
    public const string BlueprintUnknown = "deployments.blueprint_unknown";
    public const string ParameterRepeated = "deployments.parameter_repeated";
    public const string ProjectKeyInvalid = "deployments.project_key_invalid";
    public const string EnvironmentIdInvalid = "deployments.environment_id_invalid";
    public const string EnvironmentNameInvalid = "deployments.environment_name_invalid";
    public const string RequestIdInvalid = "deployments.request_id_invalid";
    public const string StackNameInvalid = "deployments.stack_name_invalid";
    public const string StackSettingsInvalid = "deployments.stack_settings_invalid";
    public const string SecretInParameters = "deployments.secret_in_parameters";
    public const string ParametersScanTooLong = "deployments.parameters_scan_too_long";
    public const string ParametersScanOutOfTime = "deployments.parameters_scan_out_of_time";
    public const string ScriptScanTooLong = "deployments.script_scan_too_long";
    public const string ScriptScanOutOfTime = "deployments.script_scan_out_of_time";
    public const string ResourceGroupNotScriptSafe = "deployments.resource_group_not_script_safe";
    public const string UnmanageModeNotPreviewable = "deployments.unmanage_mode_not_previewable";
}

/// <summary>What the stack does with a resource it managed that the new template no longer has (docs/06).</summary>
public enum ActionOnUnmanage
{
    DetachAll = 1,
    DeleteResources = 2,
    DeleteAll = 3,
}

public enum DenySettingsMode
{
    None = 1,
    DenyDelete = 2,
    DenyWriteAndDelete = 3,
}

/// <summary>The deployment stack's own settings; the approval bundle carries them (docs/06, docs/10 "Stack deny settings").</summary>
public sealed class StackSettings
{
    /// <summary>
    /// Azure's limit for principals excluded from deny settings. Azure returns no error for more, so this check is the only guard
    /// (https://learn.microsoft.com/azure/azure-resource-manager/bicep/deployment-stacks#protect-managed-resources).
    /// </summary>
    public const int ExcludedPrincipalsMaxCount = 5;

    public StackSettings(ActionOnUnmanage actionOnUnmanage, DenySettingsMode denySettingsMode, bool applyToChildScopes = false, IReadOnlyList<Guid>? excludedPrincipals = null)
    {
        var principals = excludedPrincipals ?? [];
        if (!Enum.IsDefined(actionOnUnmanage) || !Enum.IsDefined(denySettingsMode))
        {
            throw Invalid("The action on unmanage or the deny settings mode is not one the platform knows.");
        }

        if (principals.Count > ExcludedPrincipalsMaxCount || principals.Contains(Guid.Empty) || principals.Distinct().Count() != principals.Count)
        {
            throw Invalid($"Up to {ExcludedPrincipalsMaxCount} distinct principals can be excluded from deny settings.");
        }

        if (denySettingsMode == DenySettingsMode.None && (applyToChildScopes || principals.Count > 0))
        {
            throw Invalid("Excluded principals and child scopes need a deny settings mode.");
        }

        ActionOnUnmanage = actionOnUnmanage;
        DenySettingsMode = denySettingsMode;
        ApplyToChildScopes = applyToChildScopes;
        ExcludedPrincipals = [.. principals.Order()];
    }

    public static StackSettings Default { get; } = new(ActionOnUnmanage.DetachAll, DenySettingsMode.None);

    public ActionOnUnmanage ActionOnUnmanage { get; }

    public DenySettingsMode DenySettingsMode { get; }

    public bool ApplyToChildScopes { get; }

    /// <summary>In ascending order, so the same principals always hash the same.</summary>
    public IReadOnlyList<Guid> ExcludedPrincipals { get; }

    private static DomainException Invalid(string message) => new(DeploymentErrorCodes.StackSettingsInvalid, DomainErrorKind.Validation, message);
}
