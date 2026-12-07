using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Deployments;

/// <summary>
/// One deployment stack per blueprint instance, at resource group scope: <c>stack-&lt;project&gt;-&lt;env&gt;-&lt;instance&gt;</c>
/// (docs/06). Each part is letters, digits and inner hyphens only, so the name goes into a deployment script as it is.
/// </summary>
public sealed partial record StackName
{
    /// <summary>Azure's limit for a deployment stack name.</summary>
    public const int MaxLength = 90;

    private const string Prefix = "stack-";

    private StackName(string value) => Value = value;

    public string Value { get; }

    public static StackName For(string projectKey, string environmentName, string instanceName)
    {
        if (!IsSegment(projectKey) || !IsSegment(environmentName) || !IsSegment(instanceName))
        {
            throw Invalid("Each part of a stack name is letters, digits and inner hyphens.");
        }

        var value = $"{Prefix}{projectKey}-{environmentName}-{instanceName}";
        return value.Length <= MaxLength ? new StackName(value) : throw Invalid($"A stack name is at most {MaxLength} characters.");
    }

    public static bool IsSegment(string? text) => text is not null && Segment().IsMatch(text);

    public override string ToString() => Value;

    private static DomainException Invalid(string message) => new(DeploymentErrorCodes.StackNameInvalid, DomainErrorKind.Validation, message);

    [GeneratedRegex(@"\A[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Segment();
}
