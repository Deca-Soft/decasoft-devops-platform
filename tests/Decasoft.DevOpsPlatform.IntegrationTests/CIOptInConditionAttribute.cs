namespace Decasoft.DevOpsPlatform.IntegrationTests;

/// <summary>
/// Runs a local-only class on a developer machine, and on a CI agent only when the run sets the variable to 1.
/// The nightly pipeline sets it; the PR pipeline never does, so there the class stays skipped as under
/// <c>[CICondition(ConditionMode.Exclude)]</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class CIOptInConditionAttribute : ConditionBaseAttribute
{
    private static readonly bool InCI = new CIConditionAttribute(ConditionMode.Include).IsConditionMet;

    public CIOptInConditionAttribute(string variable)
        : base(ConditionMode.Include)
    {
        Variable = variable;
        IgnoreMessage = $"Runs in CI only when {variable}=1 (the nightly pipeline).";
    }

    public string Variable { get; }

    public override string GroupName => nameof(CIOptInConditionAttribute);

    public override bool IsConditionMet => Runs(InCI, Environment.GetEnvironmentVariable(Variable));

    public static bool Runs(bool inCI, string? optIn) => !inCI || optIn == "1";
}
