namespace Decasoft.DevOpsPlatform.Domain.Projects;

/// <summary>What an environment is for. <see cref="ProjectEnvironment"/> gets it as a column with the drafting increment (docs/23).</summary>
public enum EnvironmentKind
{
    Dev = 1,
    Test = 2,
    Prod = 3,
    Other = 4,
}
