using System.Text;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Projects;

namespace Decasoft.DevOpsPlatform.Application.Deployments;

/// <param name="Scope">The environment's subscription and resource group; the preview and the bundle both take it from here.</param>
/// <param name="Values">The requester's values for the blueprint's fields; the platform's own come in the other members.</param>
public sealed record DeploymentInputs(
    string BlueprintKey,
    int BlueprintVersion,
    string ProjectKey,
    int EnvironmentId,
    string EnvironmentName,
    ResourceGroupScope Scope,
    int RequestId,
    IReadOnlyDictionary<string, string?> Values);

/// <summary>
/// A registry blueprint whose compiled template passed the <see cref="TemplateGate"/> and whose parameters passed the
/// <see cref="BlueprintParameterValidator"/> and the secret scanner, with the scope it is for. The only form in which a template
/// reaches a preview or an approval bundle, and only <see cref="Prepare"/> builds one (an architecture test holds it to that).
/// </summary>
public sealed class PreparedDeployment
{
    public const string TemplateFileName = "template.json";
    public const string ParametersFileName = "params.json";

    private const string ParametersSchema = "https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#";

    private static readonly JsonWriterOptions FileFormat = new() { Indented = true, NewLine = "\n" };

    private static readonly SecretScanRefusal SecretRefusal =
        new(DeploymentErrorCodes.SecretInParameters, DeploymentErrorCodes.ParametersScanTooLong, DeploymentErrorCodes.ParametersScanOutOfTime);

    private PreparedDeployment(Blueprint blueprint, int environmentId, ResourceGroupScope scope, string templateJson, string parametersFile, string parametersJson, StackName stackName)
    {
        Blueprint = blueprint;
        EnvironmentId = environmentId;
        Scope = scope;
        TemplateJson = templateJson;
        ParametersFile = parametersFile;
        ParametersJson = parametersJson;
        StackName = stackName;
    }

    public Blueprint Blueprint { get; }

    public int EnvironmentId { get; }

    public ResourceGroupScope Scope { get; }

    public string TemplateJson { get; }

    public string ParametersFile { get; }

    /// <summary>The same values as the file's <c>parameters</c> object, the shape ARM's what-if takes.</summary>
    public string ParametersJson { get; }

    public StackName StackName { get; }

    /// <exception cref="DomainException">
    /// The first refusal's code: an unknown blueprint, a field the validator refuses, a platform value out of its range, a stack
    /// name Azure would refuse, the gate's first finding, <see cref="DeploymentErrorCodes.SecretInParameters"/>, or
    /// <see cref="DeploymentErrorCodes.ParametersScanTooLong"/> or <see cref="DeploymentErrorCodes.ParametersScanOutOfTime"/> when
    /// the secret scan of the parameters could not finish.
    /// </exception>
    public static PreparedDeployment Prepare(TemplateGate gate, DeploymentInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(inputs.Scope);
        ArgumentNullException.ThrowIfNull(inputs.Values);

        var blueprint = BlueprintRegistry.Find(inputs.BlueprintKey, inputs.BlueprintVersion)
            ?? throw new DomainException(DeploymentErrorCodes.BlueprintUnknown, DomainErrorKind.NotFound, "No blueprint has that key and version.");

        // One reading of the caller's values is both validated and written.
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (name, value) in inputs.Values.ToArray())
        {
            if (!values.TryAdd(name, value))
            {
                throw new DomainException(DeploymentErrorCodes.ParameterRepeated, DomainErrorKind.Validation, "A field was given twice.");
            }
        }

        var errors = BlueprintParameterValidator.Validate(blueprint, values);
        if (errors.Count > 0)
        {
            throw new DomainException(
                errors[0].Code,
                DomainErrorKind.Validation,
                $"The blueprint's fields are not valid: {string.Join(", ", errors.Select(error => $"{Describe(blueprint, error.Field)} {error.Code}"))}.");
        }

        RequirePlatformValues(inputs);
        var stackName = StackName.For(inputs.ProjectKey, inputs.EnvironmentId, blueprint.Key, values[blueprint.InstanceField]!);

        var templateJson = blueprint.ReadTemplateJson();
        gate.Demand(templateJson, blueprint.AllowList);

        var parametersFile = Write(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("$schema", ParametersSchema);
            writer.WriteString("contentVersion", "1.0.0.0");
            writer.WritePropertyName("parameters");
            WriteParameters(writer, blueprint, values, inputs);
            writer.WriteEndObject();
        }) + "\n";
        var parametersJson = Write(writer => WriteParameters(writer, blueprint, values, inputs));

        // A preview already sends params.json to Azure, so the scan runs here and not only when a bundle is made.
        using (var parameters = JsonDocument.Parse(parametersFile))
        {
            SecretRefusal.Demand(gate.ScanForSecrets(parameters.RootElement), "the parameters file");
        }

        return new PreparedDeployment(blueprint, inputs.EnvironmentId, inputs.Scope, templateJson, parametersFile, parametersJson, stackName);
    }

    // An unknown name is the caller's text and may hold anything, so only the blueprint's own names are repeated.
    private static string Describe(Blueprint blueprint, string field) =>
        blueprint.Fields.Any(known => string.Equals(known.Name, field, StringComparison.Ordinal)) ? field : "an unknown field";

    // The project key and environment ID reach the stack name; the environment name is free text and reaches only params.json.
    private static void RequirePlatformValues(DeploymentInputs inputs)
    {
        if (inputs.ProjectKey is not { Length: >= 2 and <= Project.KeyMaxLength } || !StackName.IsSegment(inputs.ProjectKey))
        {
            throw new DomainException(DeploymentErrorCodes.ProjectKeyInvalid, DomainErrorKind.Validation, "The project key is not one a stack name can hold.");
        }

        if (inputs.EnvironmentId < 1)
        {
            throw new DomainException(DeploymentErrorCodes.EnvironmentIdInvalid, DomainErrorKind.Validation, "An environment ID is 1 or more.");
        }

        if (inputs.EnvironmentName is not { Length: >= 1 and <= ProjectEnvironment.NameMaxLength })
        {
            throw new DomainException(DeploymentErrorCodes.EnvironmentNameInvalid, DomainErrorKind.Validation, "An environment name is 1 to 64 characters, as the template's parameter takes.");
        }

        if (inputs.RequestId < 1)
        {
            throw new DomainException(DeploymentErrorCodes.RequestIdInvalid, DomainErrorKind.Validation, "A request ID is 1 or more.");
        }
    }

    private static void WriteParameters(Utf8JsonWriter writer, Blueprint blueprint, Dictionary<string, string?> values, DeploymentInputs inputs)
    {
        writer.WriteStartObject();
        foreach (var field in blueprint.Fields)
        {
            WriteParameter(writer, field.Name, value => WriteValue(value, field, values[field.Name]!));
        }

        WriteParameter(writer, PlatformParameters.ProjectKey, value => value.WriteStringValue(inputs.ProjectKey));
        WriteParameter(writer, PlatformParameters.EnvironmentName, value => value.WriteStringValue(inputs.EnvironmentName));
        WriteParameter(writer, PlatformParameters.RequestId, value => value.WriteNumberValue(inputs.RequestId));
        writer.WriteEndObject();
    }

    private static void WriteValue(Utf8JsonWriter writer, BlueprintField field, string value)
    {
        if (field is not AddressListField)
        {
            writer.WriteStringValue(value);
            return;
        }

        writer.WriteStartArray();
        foreach (var address in AddressListField.Split(value))
        {
            writer.WriteStringValue(address);
        }

        writer.WriteEndArray();
    }

    private static void WriteParameter(Utf8JsonWriter writer, string name, Action<Utf8JsonWriter> value)
    {
        writer.WritePropertyName(name);
        writer.WriteStartObject();
        writer.WritePropertyName("value");
        value(writer);
        writer.WriteEndObject();
    }

    private static string Write(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, FileFormat))
        {
            write(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
