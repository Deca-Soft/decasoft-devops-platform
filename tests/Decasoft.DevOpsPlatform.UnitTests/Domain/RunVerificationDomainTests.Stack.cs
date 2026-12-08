using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.UnitTests.Domain;

// Round 1 (DOP-191): the deployment stack decides before the comparison, and a comparison that compared nothing decides nothing.
public sealed partial class RunVerificationDomainTests
{
    [TestMethod]
    [DataRow("Deploying")]
    [DataRow("Creating")]
    [DataRow("Validating")]
    [DataRow("Canceling")]
    public void AStackStillDeployingCouldNotBeVerifiedNeverVerifiedOrFailed(string state)
    {
        var verification = Recorded(new StackReading(state, []), new ComparedChange(Storage, PreviewChangeKind.Create, []));

        Assert.AreEqual($"{VerificationStatus.CouldNotVerify}|{VerificationFailureCodes.DeploymentInProgress}", $"{verification.Status}|{verification.FailureCode}");
    }

    [TestMethod]
    [DataRow("Failed", false)]
    [DataRow("Canceled", false)]
    [DataRow("Succeeded", true)]
    public void AStackThatEndedFailedOrCanceledOrHasFailedResourcesCouldNotBeVerified(string state, bool withFailedResource)
    {
        List<StackResource> resources = [new(Storage, StackResourceState.Applied, ErrorCode: null)];
        if (withFailedResource)
        {
            resources.Add(new(Storage + "/blobServices/default", StackResourceState.Failed, "Conflict"));
        }

        var verification = Recorded(new StackReading(state, resources), new ComparedChange(Storage, PreviewChangeKind.NoChange, []));

        Assert.AreEqual($"{VerificationStatus.CouldNotVerify}|{VerificationFailureCodes.DeploymentFailed}", $"{verification.Status}|{verification.FailureCode}");
    }

    [TestMethod]
    public void NoStackCouldNotBeVerifiedEvenWhenTheComparisonFindsADifference()
    {
        var verification = Recorded(stack: null, new ComparedChange(Storage, PreviewChangeKind.Create, []));

        Assert.AreEqual($"False|{VerificationStatus.CouldNotVerify}|{VerificationFailureCodes.DeploymentNotFound}", $"{verification.StackFound}|{verification.Status}|{verification.FailureCode}");
    }

    [TestMethod]
    public void AComparisonOfNoTemplateResourceCouldNotBeVerified()
    {
        var empty = Recorded();
        var onlyOutside = Recorded(new ComparedChange(Outside, PreviewChangeKind.Ignore, []));

        Assert.AreEqual($"{VerificationStatus.CouldNotVerify}|{VerificationFailureCodes.NothingCompared}", $"{empty.Status}|{empty.FailureCode}");
        Assert.AreEqual($"{VerificationStatus.CouldNotVerify}|{VerificationFailureCodes.NothingCompared}|1", $"{onlyOutside.Status}|{onlyOutside.FailureCode}|{onlyOutside.NotComparedCount}");
    }
}
