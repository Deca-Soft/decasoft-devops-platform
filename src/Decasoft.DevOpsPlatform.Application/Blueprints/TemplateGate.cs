using System.Text.Json;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Application.Blueprints;

public static class TemplateGateCodes
{
    public const string Malformed = "template.malformed";
    public const string TooLarge = "template.too_large";
    public const string DeploymentScript = "template.deployment_script";
    public const string TemplateLink = "template.template_link";
    public const string ListInOutput = "template.list_in_output";
    public const string ReferenceInOutput = "template.reference_in_output";
    public const string ResourceReadNotAllowed = "template.resource_read_not_allowed";
    public const string RoleNotAllowed = "template.role_not_allowed";
    public const string ResourceTypeNotAllowed = "template.resource_type_not_allowed";
    public const string ApiVersionNotAllowed = "template.api_version_not_allowed";
    public const string Module = "template.module";
    public const string Extension = "template.extension";
    public const string PolicyExemption = "template.policy_exemption";
    public const string SecretLiteral = "template.secret_literal";
    public const string SecretScanTooLong = "template.secret_scan_too_long";
    public const string SecretScanOutOfTime = "template.secret_scan_out_of_time";
}

/// <param name="Path">
/// <c>$</c>, or a section and a position such as <c>resources[1].resources[0]</c>: never a name from the template, which is
/// author text and may hold anything.
/// </param>
public sealed record TemplateGateFinding(string Code, string Path);

public sealed record TemplateGateResult(IReadOnlyList<TemplateGateFinding> Findings)
{
    public bool Passed => Findings.Count == 0;
}

/// <summary>Runs before any preview, because a preview already sends the template to Azure (docs/08 S4).</summary>
public sealed partial class TemplateGate(ISecretScanner secrets)
{
    public const int MaxTemplateLength = 256 * 1024;

    private static readonly string[] Sections = ["resources", "outputs", "parameters", "variables"];

    private static readonly SecretScanRefusal SecretRefusal =
        new(TemplateGateCodes.SecretLiteral, TemplateGateCodes.SecretScanTooLong, TemplateGateCodes.SecretScanOutOfTime);

    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 64,
    };

    public TemplateGateResult Check(string templateJson, TemplateAllowList allowList)
    {
        ArgumentNullException.ThrowIfNull(templateJson);
        ArgumentNullException.ThrowIfNull(allowList);

        if (templateJson.Length > MaxTemplateLength)
        {
            return Refused(TemplateGateCodes.TooLarge);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(templateJson, ReadOptions);
        }
        // ArgumentException: an unpaired surrogate in the string, which the parser cannot transcode.
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            return Refused(TemplateGateCodes.Malformed);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !Readable(root))
            {
                return Refused(TemplateGateCodes.Malformed);
            }

            var findings = new List<TemplateGateFinding>();
            WalkRoot(root, findings);
            if (Has(root, "imports") || Has(root, "extensions"))
            {
                findings.Add(new(TemplateGateCodes.Extension, "$"));
            }

            var variables = Variables(root, findings);
            CheckResources(root, allowList, variables, findings);
            CheckOutputs(root, variables, findings);
            CheckParameters(root, findings);
            if (SecretRefusal.CodeFor(secrets.ScanJson(root)) is { } secretCode)
            {
                findings.Add(new(secretCode, "$"));
            }

            return new TemplateGateResult([.. findings.Distinct()]);
        }
    }

    /// <exception cref="DomainException">The first finding's code; the message lists every code and place, never template text.</exception>
    public void Demand(string templateJson, TemplateAllowList allowList)
    {
        var result = Check(templateJson, allowList);
        if (!result.Passed)
        {
            throw new DomainException(
                result.Findings[0].Code,
                DomainErrorKind.Rule,
                $"The template gate refused the template: {string.Join(", ", result.Findings.Select(finding => $"{finding.Code} at {finding.Path}"))}.");
        }
    }

    /// <summary>The scanner that checks the template also checks the parameters <see cref="Deployments.PreparedDeployment"/> writes.</summary>
    internal JsonSecretScan ScanForSecrets(JsonElement json) => secrets.ScanJson(json);

    private static TemplateGateResult Refused(string code) => new([new TemplateGateFinding(code, "$")]);

    // An escaped unpaired surrogate parses, then throws wherever it is read as text.
    private static bool Readable(JsonElement root)
    {
        try
        {
            ReadText(root);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static void ReadText(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            _ = element.GetString();
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                _ = property.Name;
                ReadText(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                ReadText(item);
            }
        }
    }

    // ARM reads property names ignoring case, so two names differing only in case leave it unclear which one Azure would use.
    private static void WalkRoot(JsonElement root, List<TemplateGateFinding> findings)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in root.EnumerateObject())
        {
            Inspect(property.Name, names, "$", findings);
            var section = Sections.FirstOrDefault(name => string.Equals(name, property.Name, StringComparison.OrdinalIgnoreCase));
            if (section is null || Items(property.Value) is not { } items)
            {
                Walk(property.Value, "$", findings);
                continue;
            }

            if (property.Value.ValueKind == JsonValueKind.Object)
            {
                var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in property.Value.EnumerateObject())
                {
                    Inspect(item.Name, keys, "$", findings);
                }
            }

            for (var index = 0; index < items.Count; index++)
            {
                Walk(items[index], $"{section}[{index}]", findings);
            }
        }
    }

    private static void Walk(JsonElement element, string place, List<TemplateGateFinding> findings)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in element.EnumerateObject())
            {
                Inspect(property.Name, names, place, findings);
                Walk(property.Value, place, findings);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                Walk(item, place, findings);
            }
        }
    }

    private static void Inspect(string name, HashSet<string> seen, string place, List<TemplateGateFinding> findings)
    {
        if (!seen.Add(name))
        {
            findings.Add(new(TemplateGateCodes.Malformed, place));
        }

        if (Is(name, "templateLink") || Is(name, "parametersLink"))
        {
            findings.Add(new(TemplateGateCodes.TemplateLink, place));
        }
    }

    private static void CheckResources(JsonElement root, TemplateAllowList allowList, Dictionary<string, JsonElement> variables, List<TemplateGateFinding> findings)
    {
        if (!TryGet(root, "resources", out var resources))
        {
            return;
        }

        if (Items(resources) is not { } items)
        {
            findings.Add(new(TemplateGateCodes.Malformed, "$"));
            return;
        }

        for (var index = 0; index < items.Count; index++)
        {
            CheckResource(items[index], parentType: null, $"resources[{index}]", allowList, variables, findings);
        }
    }

    private static void CheckResource(
        JsonElement resource,
        string? parentType,
        string place,
        TemplateAllowList allowList,
        Dictionary<string, JsonElement> variables,
        List<TemplateGateFinding> findings)
    {
        if (resource.ValueKind != JsonValueKind.Object)
        {
            findings.Add(new(TemplateGateCodes.Malformed, place));
            return;
        }

        if (Has(resource, "extension") || Has(resource, "import"))
        {
            findings.Add(new(TemplateGateCodes.Extension, place));
        }

        var type = FullType(resource, parentType);
        if (type is null)
        {
            findings.Add(new(TemplateGateCodes.ResourceTypeNotAllowed, place));
        }
        else if (Is(type, "Microsoft.Resources/deploymentScripts"))
        {
            findings.Add(new(TemplateGateCodes.DeploymentScript, place));
        }
        else if (Is(type, "Microsoft.Resources/deployments"))
        {
            findings.Add(new(TemplateGateCodes.Module, place));
        }
        else if (type.EndsWith("/policyExemptions", StringComparison.OrdinalIgnoreCase))
        {
            findings.Add(new(TemplateGateCodes.PolicyExemption, place));
        }
        else
        {
            var allowed = allowList.Resources.Where(entry => Is(entry.ResourceType, type)).ToList();
            if (allowed.Count == 0)
            {
                findings.Add(new(TemplateGateCodes.ResourceTypeNotAllowed, place));
            }
            else if (!TryGetString(resource, "apiVersion", out var apiVersion) || !allowed.Any(entry => Is(entry.ApiVersion, apiVersion)))
            {
                findings.Add(new(TemplateGateCodes.ApiVersionNotAllowed, place));
            }

            if (type.EndsWith("/roleAssignments", StringComparison.OrdinalIgnoreCase) && !RoleAllowed(resource, allowList))
            {
                findings.Add(new(TemplateGateCodes.RoleNotAllowed, place));
            }
        }

        // ARM rejects a template that reads an undefined variable, so only a computed name leaves a read unknown.
        var reads = ResourceReads(resource.EnumerateObject().Where(member => !Is(member.Name, "resources")).Select(member => member.Value), variables);
        if (reads.ComputedName || reads.Calls.Any(call => !allowList.ResourceReadFunctions.Any(allowed => Is(allowed, call))))
        {
            findings.Add(new(TemplateGateCodes.ResourceReadNotAllowed, place));
        }

        if (!TryGet(resource, "resources", out var children))
        {
            return;
        }

        if (Items(children) is not { } items)
        {
            findings.Add(new(TemplateGateCodes.Malformed, place));
            return;
        }

        for (var index = 0; index < items.Count; index++)
        {
            if (type is null)
            {
                findings.Add(new(TemplateGateCodes.ResourceTypeNotAllowed, $"{place}.resources[{index}]"));
            }
            else
            {
                CheckResource(items[index], type, $"{place}.resources[{index}]", allowList, variables, findings);
            }
        }
    }

    // A child declared inside its parent names only its own segment.
    private static string? FullType(JsonElement resource, string? parentType) =>
        !TryGetString(resource, "type", out var type) || type.Length == 0 || type.StartsWith('[') ? null
        : parentType is null ? type
        : $"{parentType}/{type}";

    private static bool RoleAllowed(JsonElement resource, TemplateAllowList allowList) =>
        TryGet(resource, "properties", out var properties)
        && properties.ValueKind == JsonValueKind.Object
        && TryGetString(properties, "roleDefinitionId", out var roleDefinitionId)
        && RoleDefinition(roleDefinitionId) is { } role
        && allowList.RoleDefinitionIds.Contains(role);

    private static Guid? RoleDefinition(string roleDefinitionId)
    {
        var match = RoleDefinitionExpression().Match(roleDefinitionId);
        if (!match.Success)
        {
            match = RoleDefinitionPath().Match(roleDefinitionId);
        }

        return match.Success ? Guid.Parse(match.Groups["id"].Value) : null;
    }

    private static void CheckOutputs(JsonElement root, Dictionary<string, JsonElement> variables, List<TemplateGateFinding> findings)
    {
        if (!TryGet(root, "outputs", out var outputs))
        {
            return;
        }

        if (outputs.ValueKind != JsonValueKind.Object)
        {
            findings.Add(new(TemplateGateCodes.Malformed, "$"));
            return;
        }

        var index = 0;
        foreach (var output in outputs.EnumerateObject())
        {
            // Whoever can read the deployment reads its outputs, so the allow-list never opens them; an unknown read counts as a list call.
            var reads = ResourceReads([output.Value], variables);
            if (reads.ComputedName || reads.UndefinedName || reads.Calls.Any(IsListCall))
            {
                findings.Add(new(TemplateGateCodes.ListInOutput, $"outputs[{index}]"));
            }

            if (reads.Calls.Any(call => !IsListCall(call)))
            {
                findings.Add(new(TemplateGateCodes.ReferenceInOutput, $"outputs[{index}]"));
            }

            index++;
        }
    }

    private static bool IsListCall(string function) => function.StartsWith("list", StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, JsonElement> Variables(JsonElement root, List<TemplateGateFinding> findings)
    {
        var variables = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (!TryGet(root, "variables", out var section))
        {
            return variables;
        }

        if (section.ValueKind != JsonValueKind.Object)
        {
            findings.Add(new(TemplateGateCodes.Malformed, "$"));
            return variables;
        }

        foreach (var variable in section.EnumerateObject())
        {
            if (!Is(variable.Name, "copy"))
            {
                AddVariable(variables, variable.Name, variable.Value, findings);
            }
            else if (variable.Value.ValueKind != JsonValueKind.Array)
            {
                findings.Add(new(TemplateGateCodes.Malformed, "$"));
            }
            else
            {
                foreach (var copied in variable.Value.EnumerateArray())
                {
                    if (copied.ValueKind == JsonValueKind.Object && TryGetString(copied, "name", out var name))
                    {
                        AddVariable(variables, name, copied, findings);
                    }
                }
            }
        }

        return variables;
    }

    // Which of two variables of one name ARM would read is unclear.
    private static void AddVariable(Dictionary<string, JsonElement> variables, string name, JsonElement value, List<TemplateGateFinding> findings)
    {
        if (!variables.TryAdd(name, value))
        {
            findings.Add(new(TemplateGateCodes.Malformed, "$"));
        }
    }

    private readonly record struct Reads(IReadOnlySet<string> Calls, bool ComputedName, bool UndefinedName);

    // A list or reference call can hide behind any number of variables, so they are followed.
    private static Reads ResourceReads(IEnumerable<JsonElement> values, Dictionary<string, JsonElement> variables)
    {
        var calls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var computedName = false;
        var undefinedName = false;
        var pending = new Queue<JsonElement>(values);
        var followed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (pending.TryDequeue(out var element))
        {
            foreach (var text in Strings(element))
            {
                foreach (Match call in ResourceReadCall().Matches(text))
                {
                    calls.Add(call.Groups["name"].Value);
                }

                var literal = LiteralVariableCall().Matches(text);
                computedName |= AnyVariableCall().Count(text) != literal.Count;
                foreach (Match match in literal)
                {
                    var name = match.Groups["name"].Value;
                    if (!variables.TryGetValue(name, out var value))
                    {
                        undefinedName = true;
                    }
                    else if (followed.Add(name))
                    {
                        pending.Enqueue(value);
                    }
                }
            }
        }

        return new(calls, computedName, undefinedName);
    }

    // ARM evaluates an expression in a property name as well as in a value.
    private static IEnumerable<string> Strings(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                yield return element.GetString()!;
                break;
            case JsonValueKind.Object:
                foreach (var text in element.EnumerateObject().SelectMany(property => Strings(property.Value).Prepend(property.Name)))
                {
                    yield return text;
                }

                break;
            case JsonValueKind.Array:
                foreach (var text in element.EnumerateArray().SelectMany(Strings))
                {
                    yield return text;
                }

                break;
        }
    }

    private static void CheckParameters(JsonElement root, List<TemplateGateFinding> findings)
    {
        if (!TryGet(root, "parameters", out var parameters))
        {
            return;
        }

        if (parameters.ValueKind != JsonValueKind.Object)
        {
            findings.Add(new(TemplateGateCodes.Malformed, "$"));
            return;
        }

        JsonElement? definitions = TryGet(root, "definitions", out var section) && section.ValueKind == JsonValueKind.Object ? section : null;
        var index = 0;
        foreach (var parameter in parameters.EnumerateObject())
        {
            if (parameter.Value.ValueKind == JsonValueKind.Object && Has(parameter.Value, "defaultValue"))
            {
                switch (HoldsSecureType(parameter.Value, definitions))
                {
                    case null:
                        findings.Add(new(TemplateGateCodes.Malformed, $"parameters[{index}]"));
                        break;
                    case true:
                        findings.Add(new(TemplateGateCodes.SecretLiteral, $"parameters[{index}]"));
                        break;
                }
            }

            index++;
        }
    }

    // A languageVersion 2.0 type can hold a secure type behind $ref or inside an object, map, array, tuple or union;
    // null when a $ref names anything but one of the template's own definitions.
    private static bool? HoldsSecureType(JsonElement type, JsonElement? definitions)
    {
        var pending = new Queue<JsonElement>([type]);
        var followed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (pending.TryDequeue(out var current))
        {
            if (current.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (TryGet(current, "$ref", out var reference))
            {
                if (reference.ValueKind != JsonValueKind.String
                    || DefinitionReference().Match(reference.GetString()!) is not { Success: true } match
                    || definitions is not { } section
                    || !TryGet(section, match.Groups["name"].Value, out var definition))
                {
                    return null;
                }

                if (followed.Add(match.Groups["name"].Value))
                {
                    pending.Enqueue(definition);
                }
            }

            if (TryGetString(current, "type", out var name) && (Is(name, "securestring") || Is(name, "secureObject")))
            {
                return true;
            }

            foreach (var nested in NestedTypes(current))
            {
                pending.Enqueue(nested);
            }
        }

        return false;
    }

    private static IEnumerable<JsonElement> NestedTypes(JsonElement type)
    {
        if (TryGet(type, "properties", out var properties) && properties.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in properties.EnumerateObject())
            {
                yield return property.Value;
            }
        }

        if (TryGet(type, "items", out var items))
        {
            yield return items;
        }

        if (TryGet(type, "additionalProperties", out var additional))
        {
            yield return additional;
        }

        if (TryGet(type, "prefixItems", out var prefixItems) && prefixItems.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in prefixItems.EnumerateArray())
            {
                yield return item;
            }
        }

        if (TryGet(type, "discriminator", out var discriminator)
            && discriminator.ValueKind == JsonValueKind.Object
            && TryGet(discriminator, "mapping", out var mapping)
            && mapping.ValueKind == JsonValueKind.Object)
        {
            foreach (var variant in mapping.EnumerateObject())
            {
                yield return variant.Value;
            }
        }
    }

    private static List<JsonElement>? Items(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Array => [.. element.EnumerateArray()],
        JsonValueKind.Object => [.. element.EnumerateObject().Select(property => property.Value)],
        _ => null,
    };

    private static bool Is(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static bool Has(JsonElement element, string name) => TryGet(element, name, out _);

    private static bool TryGet(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (Is(property.Name, name))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool TryGetString(JsonElement element, string name, out string value)
    {
        value = TryGet(element, name, out var found) && found.ValueKind == JsonValueKind.String ? found.GetString()! : string.Empty;
        return found.ValueKind == JsonValueKind.String;
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9_])(?<name>list\w*|references?)\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ResourceReadCall();

    [GeneratedRegex(@"\A#/definitions/(?<name>[^/]+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex DefinitionReference();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])variables\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AnyVariableCall();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])variables\s*\(\s*'(?<name>[^']*)'\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LiteralVariableCall();

    [GeneratedRegex(@"\A\[(subscriptionResourceId|resourceId|tenantResourceId|managementGroupResourceId)\('Microsoft\.Authorization/roleDefinitions',\s*'(?<id>[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})'\)\]\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RoleDefinitionExpression();

    [GeneratedRegex(@"\A(/subscriptions/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})?/providers/Microsoft\.Authorization/roleDefinitions/(?<id>[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RoleDefinitionPath();
}
