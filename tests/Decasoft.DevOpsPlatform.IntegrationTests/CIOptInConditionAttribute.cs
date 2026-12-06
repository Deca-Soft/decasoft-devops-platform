using System.Reflection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// Unlike CICondition(Exclude), lets the nightly pipeline run a local-only class by setting its variable to 1;
// the PR pipeline never sets it, so there the class is still skipped.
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

    // A CICondition(Exclude) left beside it is ANDed with it and would skip the class in the nightly too.
    public static string? GuardProblem(Type type, string variable) =>
        type.GetCustomAttribute<CIOptInConditionAttribute>()?.Variable != variable
            ? $"{type.Name} needs [CIOptInCondition({variable})]."
            : type.GetCustomAttributes<CIConditionAttribute>().Any()
                ? $"{type.Name} also carries [CICondition], which skips it in the nightly pipeline."
                : null;

    public static IReadOnlyList<Type> LocalOnlyClasses(Assembly assembly) =>
        [.. assembly.GetTypes().Where(type => type.GetCustomAttributes<TestCategoryAttribute>().Any(category => category.TestCategories.Contains("LocalOnly")))];
}
