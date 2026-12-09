using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Names;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.UnitTests.Deployments;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

// DOP-213: a request is never created on a storage name Azure has, or on one nobody could check.
public sealed partial class ChangeRequestServiceTests
{
    [TestMethod]
    public async Task ACreateOnANameAzureHasInUseWritesNothingAndSaysTheNameIsInUse()
    {
        var setup = new Setup();
        setup.Names.Answer = NameCheckResult.InUse;

        var error = await CodeAsync(() => setup.Drafts(new RequestUser(Requester, AppRoles.Requester))
            .CreateAsync(new(Guid.NewGuid(), DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, DeploymentFixture.AccountName), CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.NameInUse, error);
        Assert.IsEmpty(setup.Store.Requests);
        Assert.IsEmpty(setup.Store.Audit);
        Assert.IsEmpty(setup.Published);
    }

    [TestMethod]
    public async Task ACreateWhoseNameCheckThePlatformMayNotRunWritesNothingAndSaysThePermissionIsMissing()
    {
        var setup = new Setup();
        setup.Names.Answer = NameCheckResult.NotChecked(NameCheckFailureCodes.PermissionMissing);

        var error = await CodeAsync(() => setup.Drafts(new RequestUser(Requester, AppRoles.Requester))
            .CreateAsync(new(Guid.NewGuid(), DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, DeploymentFixture.AccountName), CancellationToken.None));

        Assert.AreEqual(NameCheckFailureCodes.PermissionMissing, error);
        Assert.IsEmpty(setup.Store.Requests);
        Assert.IsEmpty(setup.Store.Audit);
        var logged = Assert.ContainsSingle(setup.NameCheckLog.Entries);
        Assert.AreEqual(LogLevel.Warning, logged.Level);
        Assert.Contains(new KeyValuePair<string, object?>("FailureCode", NameCheckFailureCodes.PermissionMissing), logged.State);
    }

    [TestMethod]
    public async Task ACreateAsksAzureAboutTheStorageNameInTheEnvironmentsSubscriptionAndGroup()
    {
        var setup = new Setup();

        await setup.Drafts(new RequestUser(Requester, AppRoles.Requester))
            .CreateAsync(new(Guid.NewGuid(), DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, DeploymentFixture.AccountName), CancellationToken.None);

        var asked = Assert.ContainsSingle(setup.Names.Calls);
        Assert.AreEqual((GlobalNameKind.StorageAccount, DeploymentFixture.Scope, DeploymentFixture.AccountName), asked);
        Assert.HasCount(1, setup.Store.Requests);
    }

    [TestMethod]
    public async Task ANameCheckAzureDoesNotAnswerInTimeSaysItCouldNotCheck()
    {
        var setup = new Setup();
        setup.Names.Held = new TaskCompletionSource<NameCheckResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        var checking = setup.NameChecks(new RequestUser(Requester, AppRoles.Requester))
            .CheckAsync(DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, DeploymentFixture.AccountName, CancellationToken.None);
        setup.Time.Advance(RequestNameChecks.Deadline);
        var result = await checking.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.AreEqual(NameCheckResult.NotChecked(NameCheckFailureCodes.TimedOut), result);
    }

    [TestMethod]
    public async Task ANameCheckTheCallerCancelsIsACancellationNotACheckThatFailed()
    {
        var setup = new Setup();
        setup.Names.Held = new TaskCompletionSource<NameCheckResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = new CancellationTokenSource();

        var checking = setup.NameChecks(new RequestUser(Requester, AppRoles.Requester))
            .CheckAsync(DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, DeploymentFixture.AccountName, cancel.Token);
        await cancel.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => checking);
        Assert.IsEmpty(setup.NameCheckLog.Entries);
    }

    [TestMethod]
    public async Task TheFormsCheckAsksAzureNothingAboutAnEnvironmentTheReaderCanNotSee()
    {
        var setup = new Setup();

        var result = await setup.NameChecks(new RequestUser(Outsider, AppRoles.Requester))
            .CheckAsync(DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, DeploymentFixture.AccountName, CancellationToken.None);

        Assert.AreEqual(NameCheckOutcome.Available, result.Outcome, "Not found: Create refuses it on its own.");
        Assert.IsEmpty(setup.Names.Calls);
    }

    [TestMethod]
    public async Task TheFormsCheckSaysWhatAzureAnswered()
    {
        var setup = new Setup();
        setup.Names.Answer = NameCheckResult.InUse;

        var result = await setup.NameChecks(new RequestUser(Requester, AppRoles.Requester))
            .CheckAsync(DeploymentFixture.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, DeploymentFixture.AccountName, CancellationToken.None);

        Assert.AreEqual(NameCheckResult.InUse, result);
        Assert.AreEqual(DeploymentFixture.Scope, Assert.ContainsSingle(setup.Names.Calls).Scope);
    }
}
