using System.Security.Cryptography;
using System.Text;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Deployments;

namespace Decasoft.DevOpsPlatform.UnitTests.Deployments;

// A stored approval is bound to DeploymentScriptGenerator.Version: scripts that change under the same version would be run on
// approvals given for other scripts.
[TestClass]
public sealed class ScriptVersionPinTests
{
    private static readonly Dictionary<int, (string Bash, string PowerShell)> Recorded = new()
    {
        [1] = ("d4952591316b76712a91b0e142ade5e1b781307bb93a41a8df8b942523c1d63e", "b4406dd960b55594a5245f0af1dcfa435fa848744d9b1a48d5e8d2f015ab504d"),
    };

    private static readonly DeploymentScriptGenerator.ScriptInput[] Fixture =
    [
        new(new string('a', 64), new string('b', 64), new string('c', 64), "0b1f6c2e-5a7d-4e8f-9c3b-2d4a6e8f0a1c", "rg-billing-dev",
            "stack-billing.e7.storage-private.stbilling01", ActionOnUnmanage.DetachAll, DenySettingsMode.None, ApplyToChildScopes: false, []),
        new(new string('d', 64), new string('e', 64), new string('f', 64), "9a8b7c6d-5e4f-4a3b-8c2d-1e0f9a8b7c6d", "Grupo_señal.prod-01",
            "stack-payroll.e12.storage-private.stpayroll99", ActionOnUnmanage.DetachAll, DenySettingsMode.DenyWriteAndDelete, ApplyToChildScopes: true,
            ["7d3e9a10-4b2c-4f6e-8a1d-5c7b9e2f4a60", "2a6c8e01-3b5d-4f7a-9c1e-0d2f4a6b8c9e"]),
    ];

    [TestMethod]
    public void TheScriptsAreTheOnesRecordedForTheGeneratorVersion()
    {
        var version = DeploymentScriptGenerator.Version;
        var bash = Sha256(Fixture.Select(DeploymentScriptGenerator.RenderBash));
        var powerShell = Sha256(Fixture.Select(DeploymentScriptGenerator.RenderPowerShell));

        Assert.IsTrue(
            Recorded.TryGetValue(version, out var recorded),
            $"No script hashes are recorded for DeploymentScriptGenerator.Version {version}: add [{version}] = (\"{bash}\", \"{powerShell}\") to Recorded.");
        Assert.AreEqual(
            recorded,
            (bash, powerShell),
            $"{DeploymentScriptGenerator.BashFileName} or {DeploymentScriptGenerator.PowerShellFileName} changed while DeploymentScriptGenerator.Version is still {version}. "
            + $"Raise Version to {version + 1}, so no stored approval covers the new scripts, and add [{version + 1}] = (\"{bash}\", \"{powerShell}\") to Recorded; keep the older rows.");
    }

    private static string Sha256(IEnumerable<string> scripts) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n\0\n", scripts))));
}
