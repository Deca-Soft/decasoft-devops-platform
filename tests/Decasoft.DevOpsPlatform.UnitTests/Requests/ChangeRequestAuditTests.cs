using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

[TestClass]
public sealed class ChangeRequestAuditTests
{
    private const int Requester = 7;
    private const int Approver = 9;
    private static readonly string Hash = new('c', 64);
    private static readonly DateTimeOffset At = new(2026, 12, 7, 10, 0, 0, TimeSpan.FromHours(1));

    [TestMethod]
    public void EachActionRecordsWhoTheRequestItsVersionAndItsBundle()
    {
        var created = Saved(42);
        var entries = new List<AuditEntry> { AuditEntry.RequestCreated(Guid.NewGuid(), Requester, created, At) };
        created.AddVersion(created.Version, Guid.NewGuid(), Requester, Hash, [], At);
        entries.Add(AuditEntry.RequestVersionAdded(Guid.NewGuid(), Requester, created, At));
        created.Submit(created.Version);
        entries.Add(AuditEntry.RequestSubmitted(Guid.NewGuid(), Requester, created, At));
        entries.Add(AuditEntry.RequestApproved(Guid.NewGuid(), created.Approve(created.Version, Guid.NewGuid(), Approver, Hash, isProduction: false, At), At));
        entries.Add(AuditEntry.RequestCancelled(Guid.NewGuid(), Requester, created, At));
        var rejected = Saved(43);
        rejected.AddVersion(rejected.Version, Guid.NewGuid(), Requester, Hash, [], At);
        rejected.Submit(rejected.Version);
        entries.Add(AuditEntry.RequestRejected(Guid.NewGuid(), rejected.Reject(rejected.Version, Guid.NewGuid(), Approver, Hash, isProduction: false, At), "{\"reason\":\"No.\"}", At));

        Assert.AreEqual(
            $"change_request.created|7|42||;change_request.version_added|7|42|1|{Hash};change_request.submitted|7|42|1|{Hash};"
            + $"change_request.approved|9|42|1|{Hash};change_request.cancelled|7|42|1|{Hash};change_request.rejected|9|43|1|{Hash}",
            string.Join(';', entries.Select(e => $"{e.Action}|{e.ActorUserId}|{e.ChangeRequestId}|{e.ChangeRequestVersion}|{e.BundleHash}")));
        Assert.IsTrue(entries.All(e => e.OccurredAtUtc == At && e.OccurredAtUtc.Offset == TimeSpan.Zero && e.Subject is null));
        Assert.AreEqual("{\"reason\":\"No.\"}", entries[^1].ChangeJson, "A rejection keeps its reason; no other entry holds JSON.");
        Assert.IsTrue(entries.SkipLast(1).All(e => e.ChangeJson is null));
    }

    [TestMethod]
    public void MarkingRunRecordsWhoAndTheApprovedVersionAndItsBundle()
    {
        var request = Saved(42);
        request.AddVersion(request.Version, Guid.NewGuid(), Requester, Hash, [], At);
        request.Submit(request.Version);
        request.Approve(request.Version, Guid.NewGuid(), Approver, Hash, isProduction: false, At);
        request.MarkRun(request.Version, Guid.NewGuid(), Requester, approvals: 1, isProduction: false, At);

        var entry = AuditEntry.RequestMarkedRun(Guid.NewGuid(), Requester, request, At);

        Assert.AreEqual($"change_request.marked_run|7|42|1|{Hash}", $"{entry.Action}|{entry.ActorUserId}|{entry.ChangeRequestId}|{entry.ChangeRequestVersion}|{entry.BundleHash}");
    }

    [TestMethod]
    public void VerifyingAndFailingARunRecordWhoAndTheRunVersion()
    {
        var verified = Saved(42);
        var failed = Saved(43);
        foreach (var request in new[] { verified, failed })
        {
            request.AddVersion(request.Version, Guid.NewGuid(), Requester, Hash, [], At);
            request.Submit(request.Version);
            request.Approve(request.Version, Guid.NewGuid(), Approver, Hash, isProduction: false, At);
            request.MarkRun(request.Version, Guid.NewGuid(), Requester, approvals: 1, isProduction: false, At);
        }

        verified.MarkVerified(verified.Version);
        failed.MarkFailed(failed.Version);
        var entries = new[] { AuditEntry.RequestVerified(Guid.NewGuid(), Requester, verified, At), AuditEntry.RequestFailed(Guid.NewGuid(), Requester, failed, At) };

        Assert.AreEqual(
            $"change_request.verified|7|42|1|{Hash};change_request.failed|7|43|1|{Hash}",
            string.Join(';', entries.Select(e => $"{e.Action}|{e.ActorUserId}|{e.ChangeRequestId}|{e.ChangeRequestVersion}|{e.BundleHash}")));
    }

    [TestMethod]
    public void ADecisionIsAuditedOnlyUnderItsOwnOutcome()
    {
        var request = Saved(42);
        request.AddVersion(request.Version, Guid.NewGuid(), Requester, Hash, [], At);
        request.Submit(request.Version);
        var approval = request.Approve(request.Version, Guid.NewGuid(), Approver, Hash, isProduction: false, At);

        Assert.ThrowsExactly<ArgumentException>(() => AuditEntry.RequestRejected(Guid.NewGuid(), approval, "{\"reason\":\"No.\"}", At));
    }

    [TestMethod]
    public void AnEntryNeedsACreationKeyAndASavedRequest()
    {
        var unsaved = ChangeRequest.Create(Guid.NewGuid(), Payments(), 2, "storage", "data01", Requester);

        Assert.AreEqual("audit.creation_key_required", Assert.ThrowsExactly<DomainException>(() => AuditEntry.RequestCreated(Guid.Empty, Requester, Saved(42), At)).Code);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => AuditEntry.RequestCreated(Guid.NewGuid(), Requester, unsaved, At));
    }

    // The id comes from SQL Server on save; these tests set it the way the save does.
    private static ChangeRequest Saved(int changeRequestId)
    {
        var request = ChangeRequest.Create(Guid.NewGuid(), Payments(), 2, "storage", $"data{changeRequestId}", Requester);
        typeof(AuditableEntity).GetProperty(nameof(AuditableEntity.Id))!.SetValue(request, changeRequestId);
        return request;
    }

    private static Project Payments()
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");
        typeof(AuditableEntity).GetProperty(nameof(AuditableEntity.Id))!.SetValue(project, 1);
        return project;
    }
}
