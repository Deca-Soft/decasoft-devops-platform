using System.Reflection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// Unlike CICondition(Exclude), lets a pipeline run a local-only class by setting its variable to 1;
// a CI run that doesn't set it skips the class.
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class CIOptInConditionAttribute : ConditionBaseAttribute
{
    private static readonly bool InCI = new CIConditionAttribute(ConditionMode.Include).IsConditionMet;

    public CIOptInConditionAttribute(string variable)
        : base(ConditionMode.Include)
    {
        Variable = variable;
        IgnoreMessage = $"Runs in CI only when {variable}=1.";
    }

    public string Variable { get; }

    public override string GroupName => nameof(CIOptInConditionAttribute);

    public override bool IsConditionMet => Runs(InCI, Environment.GetEnvironmentVariable(Variable));

    public static bool Runs(bool inCI, string? optIn) => !inCI || optIn == "1";

    // A CICondition(Exclude) left beside it is ANDed with it and would skip the class even in a pipeline that opts in.
    public static string? GuardProblem(Type type, params IReadOnlyList<string> allowedVariables) =>
        type.GetCustomAttribute<CIOptInConditionAttribute>()?.Variable is not { } variable || !allowedVariables.Contains(variable)
            ? $"{type.Name} needs [CIOptInCondition({string.Join(" or ", allowedVariables)})]."
            : type.GetCustomAttributes<CIConditionAttribute>().Any()
                ? $"{type.Name} also carries [CICondition], which skips it even in a pipeline that opts in."
                : null;

    public static IReadOnlyList<Type> LocalOnlyClasses(Assembly assembly) =>
        [.. assembly.GetTypes().Where(type => type.GetCustomAttributes<TestCategoryAttribute>().Any(category => category.TestCategories.Contains("LocalOnly")))];
}
