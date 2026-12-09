using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;

namespace Decasoft.DevOpsPlatform.Application.Deployments;

/// <param name="Content">
/// Written as its UTF-8 bytes; lines end in LF. deploy.ps1 starts with U+FEFF, so its bytes begin with a byte order mark.
/// </param>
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
/// script is a GUID (or GUIDs separated by spaces), a validated name, a hash or the stack's ID built from them, single-quoted for its shell; parameter values
/// stay in <c>params.json</c>. Nothing is deployed until the operator, having read the preview, types <c>deploy</c>.
/// </summary>
public sealed partial class DeploymentScriptGenerator(ISecretScanner secrets)
{
    /// <summary>
    /// Part of the bundle, and so of every stored approval (DOP-100): every change to what the scripts do raises it. Approving
    /// rebuilds the bundle with it and refuses a hash that no longer matches, so an approval never covers scripts it did not see.
    /// </summary>
    public const int Version = 1;

    public const string BashFileName = "deploy.sh";
    public const string PowerShellFileName = "deploy.ps1";

    private const string ConfirmationWord = "deploy";
    private const string ConfirmationPrompt = "Type deploy to run step 2, or anything else to stop";
    private const string Stopped = "Stopped before step 2. Nothing was deployed.";
    private const int NotApprovedExitCode = 3;

    private static readonly SecretScanRefusal SecretRefusal =
        new(DeploymentErrorCodes.SecretInParameters, DeploymentErrorCodes.ScriptScanTooLong, DeploymentErrorCodes.ScriptScanOutOfTime);

    /// <exception cref="DomainException">
    /// <see cref="DeploymentErrorCodes.ResourceGroupNotScriptSafe"/>, <see cref="DeploymentErrorCodes.UnmanageModeNotPreviewable"/>,
    /// <see cref="DeploymentErrorCodes.SecretInParameters"/> when the secret scanner flags <c>params.json</c>, or
    /// <see cref="DeploymentErrorCodes.ScriptScanTooLong"/> or <see cref="DeploymentErrorCodes.ScriptScanOutOfTime"/> when its scan
    /// could not finish.
    /// </exception>
    public GeneratedDeployment Generate(PreparedDeployment prepared, StackSettings settings)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(settings);
        DemandDeployable(prepared, settings);
        var scope = prepared.Scope;

        // A second guard: Prepare already scanned the same bytes with the gate's scanner.
        using (var parameters = JsonDocument.Parse(prepared.ParametersFile))
        {
            SecretRefusal.Demand(secrets.ScanJson(parameters.RootElement), "the parameters file");
        }

        var bundle = ApprovalBundle.Create(prepared, settings, Version);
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

    /// <summary>
    /// What the scripts can't deploy. A version, a preview and an approval demand it too, so none of them stores a bundle
    /// <see cref="Generate"/> would refuse.
    /// </summary>
    /// <exception cref="DomainException">
    /// <see cref="DeploymentErrorCodes.ResourceGroupNotScriptSafe"/> or <see cref="DeploymentErrorCodes.UnmanageModeNotPreviewable"/>.
    /// </exception>
    public static void DemandDeployable(PreparedDeployment prepared, StackSettings settings)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(settings);

        // az reads a leading hyphen as an option, and on Windows az is az.cmd, which expands its arguments inside a
        // parenthesised block: cmd.exe ends it at a value's ")".
        var resourceGroup = prepared.Scope.ResourceGroupName;
        if (resourceGroup.StartsWith('-') || resourceGroup.AsSpan().ContainsAny('(', ')'))
        {
            throw new DomainException(
                DeploymentErrorCodes.ResourceGroupNotScriptSafe,
                DomainErrorKind.Rule,
                "A resource group whose name starts with a hyphen or holds parentheses can't be deployed by script: the Azure CLI would not receive the name whole.");
        }

        // A stack deletes only as its blueprint asks: the preview reads the stack to show those deletes and refuses any other.
        if (settings.ActionOnUnmanage != ActionOnUnmanage.DetachAll && settings.ActionOnUnmanage != prepared.Blueprint.StackSettings.ActionOnUnmanage)
        {
            throw new DomainException(
                DeploymentErrorCodes.UnmanageModeNotPreviewable,
                DomainErrorKind.Rule,
                "Only a blueprint that names what its stack may delete deploys with deleteResources; every other one detaches.");
        }
    }

    private static bool Deletes(ActionOnUnmanage action) => action != ActionOnUnmanage.DetachAll;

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
            // A plain read drops NUL bytes without a sign, so redirected input is read a character at a time with NUL as the
            // delimiter, which read -n 1 returns as an empty character. At a terminal the plain read keeps line editing.
            if (step.ConfirmFirst)
            {
                script.Append('\n')
                    .Append("printf \"%s: \" ").Append(FixedText(ConfirmationPrompt)).Append('\n')
                    .Append("answer=\"\"\n")
                    .Append("held_nul=\"\"\n")
                    .Append("if [ -t 0 ]; then\n")
                    .Append("  IFS= read -r answer || true\n")
                    .Append("else\n")
                    .Append("  printf -v newline \"\\n\"\n")
                    .Append("  while IFS= read -r -n 1 -d \"\" char; do\n")
                    .Append("    if [ -z \"${char}\" ]; then\n")
                    .Append("      held_nul=1\n")
                    .Append("    elif [ \"${char}\" = \"${newline}\" ]; then\n")
                    .Append("      break\n")
                    .Append("    else\n")
                    .Append("      answer+=\"${char}\"\n")
                    .Append("    fi\n")
                    .Append("  done\n")
                    .Append("fi\n")
                    .Append("if [ -n \"${held_nul}\" ] || [ \"${answer}\" != ").Append(FixedText(ConfirmationWord)).Append(" ]; then\n")
                    .Append("  echo ").Append(FixedText(Stopped)).Append('\n')
                    .Append("  exit 0\n")
                    .Append("fi\n");
            }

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
        // The byte order mark makes Windows PowerShell 5.1 read the file as UTF-8, should it ever run it despite #Requires.
        var script = new StringBuilder()
            .Append('\uFEFF')
            .Append("#Requires -Version 7.0\n")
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
            .Append("    if (-not [string]::Equals($actual, $Expected, [System.StringComparison]::Ordinal)) {\n")
            .Append("        [Console]::Error.WriteLine(\"$Path does not match the approved SHA-256. Nothing was run.\")\n")
            .Append(CultureInfo.InvariantCulture, $"        exit {NotApprovedExitCode}\n")
            .Append("    }\n")
            .Append("}\n\n")
            .Append("Assert-ApprovedFile ").Append(PreparedDeployment.TemplateFileName).Append(' ').Append(PowerShellQuoted(input.TemplateSha256)).Append('\n')
            .Append("Assert-ApprovedFile ").Append(PreparedDeployment.ParametersFileName).Append(' ').Append(PowerShellQuoted(input.ParametersSha256)).Append('\n');

        foreach (var step in Steps(input))
        {
            // Read-Host drops a trailing carriage return from redirected input, so there the line is read raw and "deploy\r" is refused.
            // -cne compares with the invariant culture, under which ICU ignores U+0000, U+00AD and U+FEFF.
            if (step.ConfirmFirst)
            {
                script.Append('\n')
                    .Append("if ([Console]::IsInputRedirected) {\n")
                    .Append("    Write-Host -NoNewline (").Append(FixedText(ConfirmationPrompt)).Append(" + \": \")\n")
                    .Append("    $line = [System.Text.StringBuilder]::new()\n")
                    .Append("    while (($next = [Console]::In.Read()) -ne -1 -and $next -ne 10) {\n")
                    .Append("        $null = $line.Append([char]$next)\n")
                    .Append("    }\n")
                    .Append("    $answer = $line.ToString()\n")
                    .Append("}\n")
                    .Append("else {\n")
                    .Append("    $answer = Read-Host ").Append(FixedText(ConfirmationPrompt)).Append('\n')
                    .Append("}\n\n")
                    .Append("if (-not [string]::Equals($answer, ").Append(FixedText(ConfirmationWord)).Append(", [System.StringComparison]::Ordinal)) {\n")
                    .Append("    Write-Host ").Append(FixedText(Stopped)).Append('\n')
                    .Append("    exit 0\n")
                    .Append("}\n");
            }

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

    // docs/06 "Script shape" at resource group scope. Every call names its subscription instead of `az account set`, whose
    // default is shared by every shell of the operator. az deployment group what-if ignores --action-on-unmanage (docs/08-review
    // C11), so a stack that deletes is previewed with the stack what-if, which shows each delete; its result is kept for a day.
    private static List<Step> Steps(ScriptInput input)
    {
        List<Argument> stackSettings =
        [
            Word("--action-on-unmanage"), Word(StackTokens.Of(input.ActionOnUnmanage)),
            Word("--deny-settings-mode"), Word(StackTokens.Of(input.DenySettingsMode)),
        ];
        if (input.ApplyToChildScopes)
        {
            stackSettings.Add(Word("--deny-settings-apply-to-child-scopes"));
        }

        // az splits this one value on spaces
        // (https://learn.microsoft.com/azure/azure-resource-manager/bicep/deployment-stacks#protect-managed-resources).
        if (input.ExcludedPrincipals.Count > 0)
        {
            stackSettings.Add(Word("--deny-settings-excluded-principals"));
            stackSettings.Add(Value(string.Join(' ', input.ExcludedPrincipals)));
        }

        Argument[] whatIf = Deletes(input.ActionOnUnmanage)
            ?
            [
                Word("az"), Word("stack-whatif"), Word("group"), Word("create"),
                Word("--subscription"), Value(input.SubscriptionId),
                Word("--resource-group"), Value(input.ResourceGroup),
                Word("--name"), Value($"whatif-{input.BundleSha256}"),
                Word("--stack-id"), Value($"/subscriptions/{input.SubscriptionId}/resourceGroups/{input.ResourceGroup}/providers/Microsoft.Resources/deploymentStacks/{input.StackName}"),
                Word("--template-file"), Word(PreparedDeployment.TemplateFileName),
                Word("--parameters"), new(ArgumentKind.FileReference, "@" + PreparedDeployment.ParametersFileName),
                .. stackSettings,
                Word("--retention-interval"), Word("P1D"),
                Word("--validation-level"), Word("ProviderNoRbac"),
            ]
            :
            [
                Word("az"), Word("deployment"), Word("group"), Word("what-if"),
                Word("--subscription"), Value(input.SubscriptionId),
                Word("--resource-group"), Value(input.ResourceGroup),
                Word("--template-file"), Word(PreparedDeployment.TemplateFileName),
                Word("--parameters"), new(ArgumentKind.FileReference, "@" + PreparedDeployment.ParametersFileName),
                Word("--validation-level"), Word("ProviderNoRbac"),
            ];

        // No --yes: az's own confirmation shows too when the stack already exists.
        Argument[] deploy =
        [
            Word("az"), Word("stack"), Word("group"), Word("create"),
            Word("--subscription"), Value(input.SubscriptionId),
            Word("--resource-group"), Value(input.ResourceGroup),
            Word("--name"), Value(input.StackName),
            Word("--template-file"), Word(PreparedDeployment.TemplateFileName),
            Word("--parameters"), new(ArgumentKind.FileReference, "@" + PreparedDeployment.ParametersFileName),
            .. stackSettings,
        ];

        return
        [
            new("Step 1 of 3: preview the change (what-if)", whatIf, ConfirmFirst: false),
            new("Step 2 of 3: deploy the stack", deploy, ConfirmFirst: true),
            new("Step 3 of 3: verify (what-if again; expect no unexplained differences)", whatIf, ConfirmFirst: false),
        ];
    }

    private static Argument Word(string text) =>
        SafeWord().IsMatch(text) ? new(ArgumentKind.Word, text) : throw new ArgumentException("Only fixed words go into a script unquoted.", nameof(text));

    private static Argument Value(string text) => new(ArgumentKind.Value, text);

    // Single quotes mark a value; these fixed texts hold nothing either shell expands, so double quotes are safe for them.
    private static string FixedText(string text) =>
        SafeText().IsMatch(text) ? $"\"{text}\"" : throw new ArgumentException("Only fixed text with no shell characters is double-quoted.", nameof(text));

    private static string BashQuoted(string value) => $"'{value.Replace("'", "'\\''", StringComparison.Ordinal)}'";

    // PowerShell also ends a single-quoted string at U+2018, U+2019, U+201A and U+201B; doubling any of them keeps it literal.
    private static string PowerShellQuoted(string value) => $"'{PowerShellSingleQuote().Replace(value, "$0$0")}'";

    [GeneratedRegex(@"\A[A-Za-z0-9-][A-Za-z0-9._-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex SafeWord();

    [GeneratedRegex(@"\A[A-Za-z0-9 ,.]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex SafeText();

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

    private sealed record Step(string Title, IReadOnlyList<Argument> Arguments, bool ConfirmFirst);
}
