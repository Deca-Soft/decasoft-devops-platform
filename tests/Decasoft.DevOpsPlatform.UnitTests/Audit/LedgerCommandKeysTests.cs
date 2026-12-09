using Decasoft.DevOpsPlatform.Application.Audit;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.UnitTests.Settings;

namespace Decasoft.DevOpsPlatform.UnitTests.Audit;

[TestClass]
public sealed class LedgerCommandKeysTests
{
    private const int Actor = 7;
    private const string InUse = "test.key_in_use";

    private static readonly DateTimeOffset Now = new(2027, 12, 8, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeSettingStore _ledger = new();

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task AnUnusedKeyHasNoEntry()
    {
        var entry = await EntryOfAsync(Guid.NewGuid(), new LedgerCommand(AuditEntry.ProjectRenamed, Actor, AuditSubject.Project, 3));

        Assert.IsNull(entry);
    }

    [TestMethod]
    public async Task TheSameCommandFindsTheEntryItsKeyWrote()
    {
        var project = Guid.NewGuid();
        var request = Guid.NewGuid();
        await WriteAsync(AuditEntry.ProjectChange(project, AuditEntry.ProjectRenamed, Actor, AuditSubject.Project, 3, "{}", Now));
        await WriteAsync(AuditEntry.ScriptDownloaded(request, Actor, changeRequestId: 5, versionNumber: 1, new string('a', 64), Now));

        var projectEntry = await EntryOfAsync(project, new LedgerCommand(AuditEntry.ProjectRenamed, Actor, AuditSubject.Project, 3));
        var requestEntry = await EntryOfAsync(request, new LedgerCommand(AuditEntry.ChangeRequestScriptDownloaded, Actor, ChangeRequestId: 5));

        Assert.AreEqual($"{_ledger.Audit[0].Id}|{_ledger.Audit[1].Id}", $"{projectEntry}|{requestEntry}");
    }

    [TestMethod]
    [DataRow(AuditEntry.ProjectDeleted, Actor, AuditSubject.Project, 3, null, DisplayName = "another action")]
    [DataRow(AuditEntry.ProjectRenamed, Actor + 1, AuditSubject.Project, 3, null, DisplayName = "another person")]
    [DataRow(AuditEntry.ProjectRenamed, Actor, AuditSubject.Environment, 3, null, DisplayName = "another kind of subject")]
    [DataRow(AuditEntry.ProjectRenamed, Actor, AuditSubject.Project, 4, null, DisplayName = "another subject")]
    [DataRow(AuditEntry.ProjectRenamed, Actor, AuditSubject.Project, null, null, DisplayName = "no subject yet")]
    [DataRow(AuditEntry.ProjectRenamed, Actor, AuditSubject.Project, 3, 5, DisplayName = "a change request too")]
    public async Task AnotherCommandUsingTheKeyIsRefusedWithTheCallersError(string action, int actor, AuditSubject subject, int? subjectId, int? changeRequestId)
    {
        var key = Guid.NewGuid();
        await WriteAsync(AuditEntry.ProjectChange(key, AuditEntry.ProjectRenamed, Actor, AuditSubject.Project, 3, "{}", Now));

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => EntryOfAsync(key, new LedgerCommand(action, actor, subject, subjectId, changeRequestId)));

        Assert.AreEqual(InUse, refused.Code);
    }

    private async Task WriteAsync(AuditEntry entry)
    {
        _ledger.Add(entry);
        await _ledger.SaveAsync(TestContext.CancellationToken);
    }

    private Task<int?> EntryOfAsync(Guid key, LedgerCommand command) =>
        LedgerCommandKeys.EntryOfAsync(_ledger, key, command, () => new DomainException(InUse, DomainErrorKind.Conflict, "In use."), TestContext.CancellationToken);
}
