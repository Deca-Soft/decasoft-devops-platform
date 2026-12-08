using Decasoft.DevOpsPlatform.Application.Azure.Names;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Names;
using global::Azure.ResourceManager.Storage.Models;

namespace Decasoft.DevOpsPlatform.UnitTests.Azure;

// DOP-213: what the storage provider's name check answers, as the request form and Create read it.
[TestClass]
public sealed class ArmNameCheckTests
{
    [TestMethod]
    public async Task AFreeNameIsAvailableWithoutLookingInTheGroup()
    {
        var looked = false;

        var result = await ArmNameCheck.ToResultAsync(Answer(available: true), () => Task.FromResult(looked = true));

        Assert.AreEqual(NameCheckResult.Available, result);
        Assert.IsFalse(looked);
    }

    [TestMethod]
    public async Task ANameAnotherAccountHoldsIsInUse() =>
        Assert.AreEqual(NameCheckResult.InUse, await ArmNameCheck.ToResultAsync(Answer(available: false, StorageAccountNameUnavailableReason.AlreadyExists), () => Task.FromResult(false)));

    [TestMethod]
    public async Task ANameHeldByTheAccountInTheEnvironmentsOwnGroupIsAvailableForAChangeToItsStack() =>
        Assert.AreEqual(NameCheckResult.Available, await ArmNameCheck.ToResultAsync(Answer(available: false, StorageAccountNameUnavailableReason.AlreadyExists), () => Task.FromResult(true)));

    [TestMethod]
    public async Task ANameAzureDoesNotAcceptIsNotReportedAsFreeOrInUse() =>
        Assert.AreEqual(
            NameCheckResult.NotChecked(NameCheckFailureCodes.NameNotAccepted),
            await ArmNameCheck.ToResultAsync(Answer(available: false, StorageAccountNameUnavailableReason.AccountNameInvalid), () => Task.FromResult(false)));

    [TestMethod]
    public async Task AnAnswerWithoutAVerdictIsNotReportedAsFree() =>
        Assert.AreEqual(NameCheckResult.NotChecked(NameCheckFailureCodes.AzureRefused), await ArmNameCheck.ToResultAsync(Answer(available: null), () => Task.FromResult(true)));

    private static StorageAccountNameAvailabilityResult Answer(bool? available, StorageAccountNameUnavailableReason? reason = null) =>
        ArmStorageModelFactory.StorageAccountNameAvailabilityResult(available, reason, message: null);
}
