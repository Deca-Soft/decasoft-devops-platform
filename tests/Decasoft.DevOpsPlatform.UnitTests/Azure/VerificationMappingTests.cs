using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Verifications;
using global::Azure;
using global::Azure.Core;
using global::Azure.ResourceManager.Resources.DeploymentStacks.Models;
using global::Azure.ResourceManager.Resources.Deployments.Models;

namespace Decasoft.DevOpsPlatform.UnitTests.Azure;

// What the verification keeps of Azure's answers (DOP-191): paths and change types, never a property's value.
[TestClass]
public sealed partial class VerificationMappingTests
{
    private const string Storage = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/st1";
    private const string Secret = "DefaultEndpointsProtocol=https;AccountKey=c2VjcmV0LXZhbHVl";

    [TestMethod]
    public void AModifyKeepsEachPropertysPathAndChangeTypeAndNoneOfItsValues()
    {
        var change = ArmResourcesModelFactory.WhatIfChange(
            resourceId: Storage,
            changeType: WhatIfChangeType.Modify,
            before: BinaryData.FromObjectAsJson(new { properties = new { connection = "old" } }),
            after: BinaryData.FromObjectAsJson(new { properties = new { connection = Secret } }),
            delta:
            [
                ArmResourcesModelFactory.WhatIfPropertyChange("properties.connection", WhatIfPropertyChangeType.Modify, BinaryData.FromString("\"old\""), BinaryData.FromString($"\"{Secret}\"")),
                ArmResourcesModelFactory.WhatIfPropertyChange("tags.owner", WhatIfPropertyChangeType.NoEffect),
            ]);

        var kept = ArmRunVerificationReader.ToChange(change);

        Assert.AreEqual(
            $"{Storage}|{PreviewChangeKind.Modify}|properties.connection {PropertyChangeKind.Modify};tags.owner {PropertyChangeKind.NoEffect}",
            $"{kept.ResourceId}|{kept.Kind}|{string.Join(';', kept.Properties.Select(p => $"{p.Path} {p.Kind}"))}");
        Assert.DoesNotContain(Secret, $"{kept} {string.Join(' ', kept.Properties)}");
    }

    [TestMethod]
    public void EveryPropertyChangeTypeHasAKindAndAnUnknownOneIsAChange()
    {
        Assert.AreEqual(PropertyChangeKind.Create, ArmRunVerificationReader.Map(WhatIfPropertyChangeType.Create));
        Assert.AreEqual(PropertyChangeKind.Delete, ArmRunVerificationReader.Map(WhatIfPropertyChangeType.Delete));
        Assert.AreEqual(PropertyChangeKind.Modify, ArmRunVerificationReader.Map(WhatIfPropertyChangeType.Modify));
        Assert.AreEqual(PropertyChangeKind.Array, ArmRunVerificationReader.Map(WhatIfPropertyChangeType.Array));
        Assert.AreEqual(PropertyChangeKind.NoEffect, ArmRunVerificationReader.Map(WhatIfPropertyChangeType.NoEffect));
        Assert.AreEqual(PropertyChangeKind.Modify, ArmRunVerificationReader.Map((WhatIfPropertyChangeType)999), "Never mistaken for NoEffect.");
        Assert.AreEqual(PreviewChangeKind.Unknown, ArmRunVerificationReader.Map((WhatIfChangeType)999));
    }

    [TestMethod]
    public void TheStacksManagedAndFailedResourcesAreReadWithTheFailuresCodeOnly()
    {
        var stack = ArmResourcesDeploymentStacksModelFactory.DeploymentStackData(
            provisioningState: DeploymentStackProvisioningState.Failed,
            resources: [ArmResourcesDeploymentStacksModelFactory.DeploymentStackManagedResourceReference(new ResourceIdentifier(Storage))],
            failedResources: [ArmResourcesDeploymentStacksModelFactory.DeploymentStackResourceReferenceExtended(
                new ResourceIdentifier(Storage + "/blobServices/default"), error: new ResponseError("Conflict", $"The value {Secret} is in use."))]);

        var reading = ArmRunVerificationReader.ToReading(stack);

        Assert.AreEqual(
            $"failed|{Storage} Applied ;{Storage}/blobServices/default Failed Conflict",
            $"{reading.ProvisioningState?.ToLowerInvariant()}|{string.Join(';', reading.Resources.Select(r => $"{r.ResourceId} {r.State} {r.ErrorCode}"))}");
    }
}
