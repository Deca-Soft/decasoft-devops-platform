using Decasoft.DevOpsPlatform.Application.Azure.Names;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Names;
using global::Azure.ResourceManager.AppService.Models;
using global::Azure.ResourceManager.KeyVault.Models;
using global::Azure.ResourceManager.Sql.Models;
using global::Azure.ResourceManager.Storage.Models;

namespace Decasoft.DevOpsPlatform.UnitTests.Azure;

// DOP-213: what each provider's name check answers, as the request form and Create read it.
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


    [TestMethod]
    [DataRow("storage-private", GlobalNameKind.StorageAccount)]
    [DataRow("appservice-private", GlobalNameKind.WebApp)]
    [DataRow("sql-database-private", GlobalNameKind.SqlServer)]
    [DataRow("keyvault-private", GlobalNameKind.KeyVault)]
    public void EachBlueprintWhoseInstanceNameIsUniqueAcrossAzureHasItChecked(string blueprintKey, GlobalNameKind kind) =>
        Assert.AreEqual(kind, BlueprintRegistry.All.Where(b => b.Key == blueprintKey).MaxBy(b => b.Version)!.GlobalInstanceName);

    // Each provider answers in its own shape; each reads the same way: taken elsewhere is in use, taken in the own group is free.
    [TestMethod]
    [DataRow(GlobalNameKind.WebApp)]
    [DataRow(GlobalNameKind.SqlServer)]
    [DataRow(GlobalNameKind.KeyVault)]
    public async Task EachProvidersAnswerReadsAsTheStorageOneDoes(GlobalNameKind kind)
    {
        var read = new[]
        {
            await Read(kind, available: true, taken: false, inOwnGroup: false),
            await Read(kind, available: false, taken: true, inOwnGroup: false),
            await Read(kind, available: false, taken: true, inOwnGroup: true),
            await Read(kind, available: false, taken: false, inOwnGroup: false),
            await Read(kind, available: null, taken: false, inOwnGroup: true),
        };

        CollectionAssert.AreEqual(
            new[] { NameCheckResult.Available, NameCheckResult.InUse, NameCheckResult.Available, NameCheckResult.NotChecked(NameCheckFailureCodes.NameNotAccepted), NameCheckResult.NotChecked(NameCheckFailureCodes.AzureRefused) },
            read);
    }

    private static Task<NameCheckResult> Read(GlobalNameKind kind, bool? available, bool taken, bool inOwnGroup)
    {
        Func<Task<bool>> group = () => Task.FromResult(inOwnGroup);
        return kind switch
        {
            GlobalNameKind.WebApp => ArmNameCheck.ToResultAsync(
                // The App Service factory refuses a missing reason, so the answers without one carry Invalid, which a verdict outweighs.
                ArmAppServiceModelFactory.AppServiceNameAvailabilityResult(available, taken ? AppServiceNameUnavailableReason.AlreadyExists : AppServiceNameUnavailableReason.Invalid, message: null), group),
            GlobalNameKind.SqlServer => ArmNameCheck.ToResultAsync(
                ArmSqlModelFactory.SqlNameAvailabilityResponse(name: null, available, available is false ? (taken ? SqlNameUnavailableReason.AlreadyExists : SqlNameUnavailableReason.Invalid) : null, message: null), group),
            _ => ArmNameCheck.ToResultAsync(
                ArmKeyVaultModelFactory.KeyVaultNameAvailabilityResult(available, available is false ? (taken ? KeyVaultNameUnavailableReason.AlreadyExists : KeyVaultNameUnavailableReason.AccountNameInvalid) : null, message: null), group),
        };
    }

    private static StorageAccountNameAvailabilityResult Answer(bool? available, StorageAccountNameUnavailableReason? reason = null) =>
        ArmStorageModelFactory.StorageAccountNameAvailabilityResult(available, reason, message: null);
}
