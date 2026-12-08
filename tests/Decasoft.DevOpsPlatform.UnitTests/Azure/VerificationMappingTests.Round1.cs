using Decasoft.DevOpsPlatform.Application.Azure.Verifications;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Verifications;
using global::Azure.ResourceManager.Resources.Deployments.Models;

namespace Decasoft.DevOpsPlatform.UnitTests.Azure;

// Round 1 (DOP-191): an array whose every element change has no effect is no difference, and what-if's diagnostics decide nothing.
public sealed partial class VerificationMappingTests
{
    [TestMethod]
    public void AnArrayWhoseEveryChildChangeHasNoEffectHasNoEffectAndOneThatChangesIsAnArrayChange()
    {
        var change = ArmResourcesModelFactory.WhatIfChange(
            resourceId: Storage,
            changeType: WhatIfChangeType.Modify,
            delta:
            [
                Array("properties.networkAcls.ipRules", Child(WhatIfPropertyChangeType.NoEffect), Array("0", Child(WhatIfPropertyChangeType.NoEffect))),
                Array("properties.cors", Child(WhatIfPropertyChangeType.NoEffect), Child(WhatIfPropertyChangeType.Modify)),
                Array("properties.empty"),
            ]);

        var kept = ArmRunVerificationReader.ToChange(change);

        Assert.AreEqual(
            $"properties.networkAcls.ipRules {PropertyChangeKind.NoEffect};properties.cors {PropertyChangeKind.Array};properties.empty {PropertyChangeKind.Array}",
            string.Join(';', kept.Properties.Select(p => $"{p.Path} {p.Kind}")));
    }

    [TestMethod]
    public void WhatIfDiagnosticsEndTheCheckAsCouldNotVerifyWithTheirCodeOnly()
    {
        var result = ArmResourcesModelFactory.WhatIfOperationResult(
            status: "Succeeded",
            changes: [ArmResourcesModelFactory.WhatIfChange(resourceId: Storage, changeType: WhatIfChangeType.NoChange)],
            diagnostics: [ArmResourcesModelFactory.DeploymentDiagnosticsDefinition(level: Level.Warning, code: "NestedDeploymentShortCircuited", message: $"The value {Secret} was skipped.")]);

        var error = Assert.ThrowsExactly<VerificationFailedException>(() => ArmRunVerificationReader.ToChanges(result));

        Assert.AreEqual($"{VerificationFailureCodes.WhatIfDiagnostics}|NestedDeploymentShortCircuited", $"{error.FailureCode}|{error.AzureErrorCode}");
        Assert.DoesNotContain(Secret, error.Message);
    }

    private static WhatIfPropertyChange Child(WhatIfPropertyChangeType type) => ArmResourcesModelFactory.WhatIfPropertyChange("0", type);

    private static WhatIfPropertyChange Array(string path, params WhatIfPropertyChange[] children) =>
        ArmResourcesModelFactory.WhatIfPropertyChange(path, WhatIfPropertyChangeType.Array, children: children);
}
