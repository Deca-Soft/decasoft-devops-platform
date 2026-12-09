using System.Globalization;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Deployments;

/// <summary>
/// One deployment stack per blueprint instance, at resource group scope:
/// <c>stack-&lt;project&gt;.e&lt;environment ID&gt;.&lt;blueprint&gt;.&lt;instance&gt;</c> (docs/06). Azure allows
/// <c>^[-\w\._\(\)]+$</c>; the project key, blueprint key and instance are held to letters, digits and inner hyphens, so the
/// name goes into a deployment script as it is, and no segment holds the dot that separates them.
/// </summary>
public sealed partial record StackName
{
    /// <summary>
    /// Azure's limit for a deployment stack name
    /// (https://learn.microsoft.com/azure/templates/microsoft.resources/deploymentstacks#property-values).
    /// </summary>
    public const int MaxLength = 90;

    private const string Prefix = "stack-";

    private StackName(string value) => Value = value;

    public string Value { get; }

    public static StackName For(string projectKey, int environmentId, string blueprintKey, string instanceName)
    {
        if (!IsSegment(projectKey) || environmentId < 1 || !IsSegment(blueprintKey) || !IsSegment(instanceName))
        {
            throw Invalid("A stack name's project key, blueprint key and instance are letters, digits and inner hyphens, and its environment ID is 1 or more.");
        }

        var value = string.Create(CultureInfo.InvariantCulture, $"{Prefix}{projectKey}.e{environmentId}.{blueprintKey}.{instanceName}");
        return value.Length <= MaxLength ? new StackName(value) : throw Invalid($"A stack name is at most {MaxLength} characters.");
    }

    /// <summary>The longest instance name the stack name leaves room for after its project key, environment and blueprint.</summary>
    public static int MaxInstanceLength(string projectKey, int environmentId, string blueprintKey) =>
        MaxLength - string.Create(CultureInfo.InvariantCulture, $"{Prefix}{projectKey}.e{environmentId}.{blueprintKey}.").Length;

    public static bool IsSegment(string? text) => text is not null && Segment().IsMatch(text);

    public override string ToString() => Value;

    private static DomainException Invalid(string message) => new(DeploymentErrorCodes.StackNameInvalid, DomainErrorKind.Validation, message);

    [GeneratedRegex(@"\A[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Segment();
}
