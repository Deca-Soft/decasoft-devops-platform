using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;

namespace Decasoft.DevOpsPlatform.Application.Deployments;

/// <param name="Content">Written as UTF-8 without a byte order mark; lines end in LF.</param>
public sealed record DeploymentFile(string Name, string Content);

public sealed class GeneratedDeployment
{
    internal GeneratedDeployment(ApprovalBundle bundle, DeploymentFile template, DeploymentFile parameters, DeploymentFile bash, DeploymentFile powerShell)
    {
        Bundle = bundle;
        Template = template;
        Parameters = parameters;
        Bash = bash;
        PowerShell = powerShell;
    }

    public ApprovalBundle Bundle { get; }

    public DeploymentFile Template { get; }

    public DeploymentFile Parameters { get; }

    public DeploymentFile Bash { get; }

    public DeploymentFile PowerShell { get; }
}

/// <summary>
/// Builds the approval bundle and renders the docs/06 steps for bash and PowerShell from one step list. Every value in a
/// script is a GUID, a validated name or a hash, single-quoted for its shell; parameter values stay in <c>params.json</c>.
/// </summary>
public sealed partial class DeploymentScriptGenerator(ISecretScanner secrets)
{
    /// <summary>Part of the bundle: a change to what the scripts do is a new version, so it needs a new approval.</summary>
    public const int Version = 1;

    public const string BashFileName = "deploy.sh";
    public const string PowerShellFileName = "deploy.ps1";

    private const int NotApprovedExitCode = 3;

    /// <exception cref="DomainException">
    /// <see cref="DeploymentErrorCodes.ResourceGroupParentheses"/> when the resource group's name holds a parenthesis, and
    /// <see cref="DeploymentErrorCodes.SecretInParameters"/> when the secret scanner flags <c>params.json</c>.
    /// </exception>
    public GeneratedDeployment Generate(PreparedDeployment prepared, ResourceGroupScope scope, StackSettings settings)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(settings);

        // On Windows az is az.cmd, which expands its arguments inside a parenthesised block: cmd.exe ends it at a value's ")".
        if (scope.ResourceGroupName.AsSpan().ContainsAny('(', ')'))
        {
            throw new DomainException(
                DeploymentErrorCodes.ResourceGroupParentheses,
                DomainErrorKind.Rule,
                "A resource group whose name holds parentheses can be previewed but not deployed by script: the Azure CLI on Windows would not receive the name whole.");
        }

        using (var parameters = JsonDocument.Parse(prepared.ParametersFile))
        {
            if (secrets.ScanJson(parameters.RootElement).Found)
            {
                throw new DomainException(
                    DeploymentErrorCodes.SecretInParameters,
                    DomainErrorKind.Rule,
                    "The parameters file holds text that looks like a secret; secrets never go into a parameters file.");
            }
        }

        var bundle = ApprovalBundle.Create(prepared, scope, settings, Version);
        var input = new ScriptInput(
            bundle.Sha256,
            bundle.TemplateSha256,
            bundle.ParametersSha256,
            scope.SubscriptionId.ToString("D", CultureInfo.InvariantCulture),
            scope.ResourceGroupName,
            bundle.StackName.Value,
            settings.ActionOnUnmanage,
            settings.DenySettingsMode,
            settings.ApplyToChildScopes,
            [.. settings.ExcludedPrincipals.Select(principal => principal.ToString("D", CultureInfo.InvariantCulture))]);

        return new GeneratedDeployment(
            bundle,
            new DeploymentFile(PreparedDeployment.TemplateFileName, bundle.TemplateJson),
            new DeploymentFile(PreparedDeployment.ParametersFileName, bundle.ParametersFile),
            new DeploymentFile(BashFileName, RenderBash(input)),
            new DeploymentFile(PowerShellFileName, RenderPowerShell(input)));
    }

    internal static string RenderBash(ScriptInput input)
    {
        var script = new StringBuilder()
            .Append("#!/usr/bin/env bash\n")
            .Append("set -euo pipefail\n\n")
            .Append("approval_bundle=").Append(BashQuoted(input.BundleSha256)).Append('\n')
            .Append("echo \"Approval bundle: ${approval_bundle}\"\n")
            .Append("cd -- \"$(dirname -- \"${BASH_SOURCE[0]}\")\"\n\n")
            .Append("sha256_of() {\n")
            .Append("  if command -v sha256sum >/dev/null 2>&1; then\n")
            .Append("    sha256sum -- \"$1\"\n")
            .Append("  else\n")
            .Append("    shasum -a 256 -- \"$1\"\n")
            .Append("  fi\n")
            .Append("}\n\n")
            .Append("require_approved() {\n")
            .Append("  local line\n")
            .Append("  if ! line=\"$(sha256_of \"$1\" 2>/dev/null)\" || [ \"${line%% *}\" != \"$2\" ]; then\n")
            .Append("    echo \"$1 does not match the approved SHA-256. Nothing was run.\" >&2\n")
            .Append(CultureInfo.InvariantCulture, $"    exit {NotApprovedExitCode}\n")
            .Append("  fi\n")
            .Append("}\n\n")
            .Append("require_approved ").Append(PreparedDeployment.TemplateFileName).Append(' ').Append(BashQuoted(input.TemplateSha256)).Append('\n')
            .Append("require_approved ").Append(PreparedDeployment.ParametersFileName).Append(' ').Append(BashQuoted(input.ParametersSha256)).Append('\n');

        foreach (var step in Steps(input))
        {
            script.Append('\n')
                .Append("echo \"").Append(step.Title).Append("\"\n")
                .Append(string.Join(' ', step.Arguments.Select(argument => argument.Kind switch
                {
                    ArgumentKind.Value => BashQuoted(argument.Text),
                    _ => argument.Text,
                })))
                .Append('\n');
        }

        return script.ToString();
    }

    internal static string RenderPowerShell(ScriptInput input)
    {
        var script = new StringBuilder()
            .Append("$ErrorActionPreference = \"Stop\"\n\n")
            .Append("$approvalBundle = ").Append(PowerShellQuoted(input.BundleSha256)).Append('\n')
            .Append("Write-Host \"Approval bundle: $approvalBundle\"\n")
            .Append("Set-Location -LiteralPath $PSScriptRoot\n\n")
            .Append("function Assert-ApprovedFile([string] $Path, [string] $Expected) {\n")
            .Append("    $actual = $null\n")
            .Append("    try {\n")
            .Append("        $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()\n")
            .Append("    }\n")
            .Append("    catch {\n")
            .Append("        $actual = $null\n")
            .Append("    }\n\n")
            .Append("    if ($actual -cne $Expected) {\n")
            .Append("        [Console]::Error.WriteLine(\"$Path does not match the approved SHA-256. Nothing was run.\")\n")
            .Append(CultureInfo.InvariantCulture, $"        exit {NotApprovedExitCode}\n")
            .Append("    }\n")
            .Append("}\n\n")
            .Append("Assert-ApprovedFile ").Append(PreparedDeployment.TemplateFileName).Append(' ').Append(PowerShellQuoted(input.TemplateSha256)).Append('\n')
            .Append("Assert-ApprovedFile ").Append(PreparedDeployment.ParametersFileName).Append(' ').Append(PowerShellQuoted(input.ParametersSha256)).Append('\n');

        foreach (var step in Steps(input))
        {
            script.Append('\n')
                .Append("Write-Host \"").Append(step.Title).Append("\"\n")
                .Append(string.Join(' ', step.Arguments.Select(argument => argument.Kind switch
                {
                    ArgumentKind.Value => PowerShellQuoted(argument.Text),
                    ArgumentKind.FileReference => $"\"{argument.Text}\"",
                    _ => argument.Text,
                })))
                .Append('\n')
                .Append("if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }\n");
        }

        return script.ToString();
    }

    // docs/06 "Script shape" at resource group scope. Step 2b (stack what-if) needs a stored stack ID, so it is left out for now.
    private static List<Step> Steps(ScriptInput input)
    {
        Argument[] whatIf =
        [
            Word("az"), Word("deployment"), Word("group"), Word("what-if"),
            Word("--resource-group"), Value(input.ResourceGroup),
            Word("--template-file"), Word(PreparedDeployment.TemplateFileName),
            Word("--parameters"), new(ArgumentKind.FileReference, "@" + PreparedDeployment.ParametersFileName),
            Word("--validation-level"), Word("ProviderNoRbac"),
        ];

        List<Argument> deploy =
        [
            Word("az"), Word("stack"), Word("group"), Word("create"),
            Word("--name"), Value(input.StackName),
            Word("--resource-group"), Value(input.ResourceGroup),
            Word("--template-file"), Word(PreparedDeployment.TemplateFileName),
            Word("--parameters"), new(ArgumentKind.FileReference, "@" + PreparedDeployment.ParametersFileName),
            Word("--action-on-unmanage"), Word(StackTokens.Of(input.ActionOnUnmanage)),
            Word("--deny-settings-mode"), Word(StackTokens.Of(input.DenySettingsMode)),
        ];
        if (input.ApplyToChildScopes)
        {
            deploy.Add(Word("--deny-settings-apply-to-child-scopes"));
        }

        if (input.ExcludedPrincipals.Count > 0)
        {
            deploy.Add(Word("--deny-settings-excluded-principals"));
            deploy.AddRange(input.ExcludedPrincipals.Select(Value));
        }

        deploy.Add(Word("--yes"));

        return
        [
            new("Step 1 of 4: select the subscription", [Word("az"), Word("account"), Word("set"), Word("--subscription"), Value(input.SubscriptionId)]),
            new("Step 2 of 4: preview the change (what-if)", whatIf),
            new("Step 3 of 4: deploy the stack", deploy),
            new("Step 4 of 4: verify (what-if again; expect no unexplained differences)", whatIf),
        ];
    }

    private static Argument Word(string text) =>
        SafeWord().IsMatch(text) ? new(ArgumentKind.Word, text) : throw new ArgumentException("Only fixed words go into a script unquoted.", nameof(text));

    private static Argument Value(string text) => new(ArgumentKind.Value, text);

    private static string BashQuoted(string value) => $"'{value.Replace("'", "'\\''", StringComparison.Ordinal)}'";

    // PowerShell also ends a single-quoted string at U+2018, U+2019, U+201A and U+201B; doubling any of them keeps it literal.
    private static string PowerShellQuoted(string value) => $"'{PowerShellSingleQuote().Replace(value, "$0$0")}'";

    [GeneratedRegex(@"\A[A-Za-z0-9-][A-Za-z0-9._-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex SafeWord();

    [GeneratedRegex(@"['‘’‚‛]", RegexOptions.CultureInvariant)]
    private static partial Regex PowerShellSingleQuote();

    internal sealed record ScriptInput(
        string BundleSha256,
        string TemplateSha256,
        string ParametersSha256,
        string SubscriptionId,
        string ResourceGroup,
        string StackName,
        ActionOnUnmanage ActionOnUnmanage,
        DenySettingsMode DenySettingsMode,
        bool ApplyToChildScopes,
        IReadOnlyList<string> ExcludedPrincipals);

    private enum ArgumentKind
    {
        Word,
        Value,
        FileReference,
    }

    private sealed record Argument(ArgumentKind Kind, string Text);

    private sealed record Step(string Title, IReadOnlyList<Argument> Arguments);
}
