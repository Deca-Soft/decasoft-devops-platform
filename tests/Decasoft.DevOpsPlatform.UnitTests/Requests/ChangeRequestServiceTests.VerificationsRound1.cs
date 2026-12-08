using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

// Round 1 (DOP-191): Verify again says whether it queued a check, and the job logs a result as recorded only when it was.
public sealed partial class ChangeRequestServiceTests
{
    [TestMethod]
    public async Task VerifyAgainAnswersWhetherItQueuedACheck()
    {
        var setup = new Setup();
        var requestId = await FailedAsync(setup);
        var user = new RequestUser(Requester, AppRoles.Requester);

        var first = await setup.Runs(user).VerifyAgainAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None);
        var second = await setup.Runs(user).VerifyAgainAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None);

        Assert.AreEqual("True|False", $"{first}|{second}");
    }

    [TestMethod]
    public async Task ALateResultAnswersThatItRecordedNothing()
    {
        var setup = new Setup();
        await RunAsync(setup);
        await setup.PassAsync();
        var finished = Latest(setup);

        var recorded = await setup.Results.RecordAsync(finished.Id, finished.Version - 1, new([new(Storage, PreviewChangeKind.Create, [])], Stack: null), CancellationToken.None);

        Assert.IsFalse(recorded);
    }

    [TestMethod]
    public async Task AResultForAVerificationFinishedMeanwhileIsLoggedAsAlreadyFinishedNotAsRecorded()
    {
        var setup = new Setup();
        await RunAsync(setup);
        setup.Reader.Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pass = setup.PassAsync();
        await setup.Reader.Reached.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var running = Latest(setup);
        await setup.Results.FailAsync(running.Id, running.Version, VerificationFailureCodes.AzureError, azureErrorCode: null, CancellationToken.None);

        setup.Reader.Held.SetResult();
        await pass;

        var templates = setup.WorkerLogs.Entries.Select(e => e.State.FirstOrDefault(p => p.Key == "{OriginalFormat}").Value as string).ToList();
        Assert.IsFalse(templates.Any(t => t?.Contains("recorded {ChangeCount}", StringComparison.Ordinal) == true), string.Join(Environment.NewLine, templates));
        Assert.ContainsSingle(templates.Where(t => t?.Contains("was already finished", StringComparison.Ordinal) == true));
    }
}
