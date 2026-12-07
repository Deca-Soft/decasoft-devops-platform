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
    public const string RoleNotAllowed = "template.role_not_allowed";
    public const string ResourceTypeNotAllowed = "template.resource_type_not_allowed";
    public const string ApiVersionNotAllowed = "template.api_version_not_allowed";
    public const string Module = "template.module";
    public const string Extension = "template.extension";
    public const string PolicyExemption = "template.policy_exemption";
    public const string SecretLiteral = "template.secret_literal";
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

/// <summary>
/// The deterministic check of a compiled ARM template before any preview, since a preview already sends the template to Azure
/// (docs/08 S4). Anything it cannot read exactly is refused. Deployment scripts, modules and policy exemptions are refused even
/// when an allow-list names them.
/// </summary>
public sealed partial class TemplateGate(ISecretScanner secrets)
{
    public const int MaxTemplateLength = 256 * 1024;

    private static readonly string[] Sections = ["resources", "outputs", "parameters", "variables"];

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
        catch (JsonException)
        {
            return Refused(TemplateGateCodes.Malformed);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Refused(TemplateGateCodes.Malformed);
            }

            var findings = new List<TemplateGateFinding>();
            WalkRoot(root, findings);
            if (Has(root, "imports") || Has(root, "extensions"))
            {
                findings.Add(new(TemplateGateCodes.Extension, "$"));
            }

            CheckResources(root, allowList, findings);
            CheckOutputs(root, findings);
            CheckParameters(root, findings);
            if (secrets.ScanJson(root).Found)
            {
                findings.Add(new(TemplateGateCodes.SecretLiteral, "$"));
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

    private static TemplateGateResult Refused(string code) => new([new TemplateGateFinding(code, "$")]);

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

    private static void CheckResources(JsonElement root, TemplateAllowList allowList, List<TemplateGateFinding> findings)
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
            CheckResource(items[index], parentType: null, $"resources[{index}]", allowList, findings);
        }
    }

    private static void CheckResource(JsonElement resource, string? parentType, string place, TemplateAllowList allowList, List<TemplateGateFinding> findings)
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
                CheckResource(items[index], type, $"{place}.resources[{index}]", allowList, findings);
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

    private static void CheckOutputs(JsonElement root, List<TemplateGateFinding> findings)
    {
        var variables = Variables(root, findings);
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
            if (ReachesListCall(output.Value, variables))
            {
                findings.Add(new(TemplateGateCodes.ListInOutput, $"outputs[{index}]"));
            }

            index++;
        }
    }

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
                variables[variable.Name] = variable.Value;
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
                        variables[name] = copied;
                    }
                }
            }
        }

        return variables;
    }

    // An output can reach a list call through variables, so they are followed; a name the gate can't resolve counts as one.
    private static bool ReachesListCall(JsonElement output, Dictionary<string, JsonElement> variables)
    {
        var pending = new Queue<JsonElement>([output]);
        var followed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (pending.TryDequeue(out var element))
        {
            foreach (var text in Strings(element))
            {
                if (ListCall().IsMatch(text))
                {
                    return true;
                }

                var literal = LiteralVariableCall().Matches(text);
                if (AnyVariableCall().Count(text) != literal.Count)
                {
                    return true;
                }

                foreach (Match match in literal)
                {
                    var name = match.Groups["name"].Value;
                    if (!variables.TryGetValue(name, out var value))
                    {
                        return true;
                    }

                    if (followed.Add(name))
                    {
                        pending.Enqueue(value);
                    }
                }
            }
        }

        return false;
    }

    private static IEnumerable<string> Strings(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                yield return element.GetString()!;
                break;
            case JsonValueKind.Object:
                foreach (var text in element.EnumerateObject().SelectMany(property => Strings(property.Value)))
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

        var index = 0;
        foreach (var parameter in parameters.EnumerateObject())
        {
            if (parameter.Value.ValueKind == JsonValueKind.Object
                && TryGetString(parameter.Value, "type", out var type)
                && (Is(type, "securestring") || Is(type, "secureObject"))
                && Has(parameter.Value, "defaultValue"))
            {
                findings.Add(new(TemplateGateCodes.SecretLiteral, $"parameters[{index}]"));
            }

            index++;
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

    [GeneratedRegex(@"(?<![A-Za-z0-9_])list\w*\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ListCall();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])variables\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AnyVariableCall();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])variables\s*\(\s*'(?<name>[^']*)'\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LiteralVariableCall();

    [GeneratedRegex(@"\A\[(subscriptionResourceId|resourceId|tenantResourceId|managementGroupResourceId)\('Microsoft\.Authorization/roleDefinitions',\s*'(?<id>[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})'\)\]\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RoleDefinitionExpression();

    [GeneratedRegex(@"\A(/subscriptions/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})?/providers/Microsoft\.Authorization/roleDefinitions/(?<id>[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RoleDefinitionPath();
}
