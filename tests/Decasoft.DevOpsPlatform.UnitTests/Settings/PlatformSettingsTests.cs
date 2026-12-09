using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Settings;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Settings;
using Decasoft.DevOpsPlatform.UnitTests.Requests;
using Decasoft.DevOpsPlatform.UnitTests.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Settings;

[TestClass]
public sealed class PlatformSettingsTests
{
    private const int AdminId = 7;
    private const string Reason = "Raised after the first month's real numbers.";

    private static readonly DateTimeOffset Now = new(2027, 12, 8, 9, 0, 0, TimeSpan.Zero);
    private static readonly string LooksLikeAToken = "ghp_" + string.Concat(Enumerable.Range(0, 36).Select(i => "Qm7Xk2Vb9TzR4wLp"[(i * 7) % 16]));

    private readonly FakeSettingStore _store = new();
    private readonly FakeTimeProvider _time = new(Now);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task ASettingReadsAsItsDefaultAtVersionZeroUntilItIsChanged()
    {
        var before = await Admin().GetAsync(TestSettings.Limit, TestContext.CancellationToken);
        await ChangeLimitAsync(20);
        var after = await Admin().GetAsync(TestSettings.Limit, TestContext.CancellationToken);

        Assert.AreEqual(new SettingDto<int>(10, 0, null), before);
        Assert.AreEqual(new SettingDto<int>(20, 1, Now), after);
    }

    [TestMethod]
    public async Task ASettingChangeWritesOneAuditEntryWithTheSettingsNameTheValueBeforeAndAfterAndTheReason()
    {
        await ChangeLimitAsync(20, reason: $"  {Reason}  ");
        _time.Advance(TimeSpan.FromMinutes(5));
        await ChangeLimitAsync(30, expectedVersion: 1, reason: "Thirty, after the second month.");

        Assert.HasCount(2, _store.Audit);
        var first = _store.Audit[0];
        Assert.AreEqual(
            $"{AuditEntry.SettingChanged}|{AdminId}|{AuditSubject.Setting}|{_store.Versions[0].Id}|{Now:O}",
            $"{first.Action}|{first.ActorUserId}|{first.Subject}|{first.SubjectId}|{first.OccurredAtUtc:O}");
        var change = FakeSettingStore.ChangeOf(first);
        Assert.AreEqual(
            $"{TestSettings.Limit.Name}|10|20|{Reason}",
            $"{change.GetProperty("setting").GetString()}|{change.GetProperty("before").GetInt32()}|{change.GetProperty("after").GetInt32()}|{change.GetProperty("reason").GetString()}");
        var second = FakeSettingStore.ChangeOf(_store.Audit[1]);
        Assert.AreEqual("20|30", $"{second.GetProperty("before").GetInt32()}|{second.GetProperty("after").GetInt32()}");
    }

    [TestMethod]
    public async Task TheAuditEntryOfAChangeIsSavedWhileTheSettingStillHoldsTheValueBefore()
    {
        await ChangeLimitAsync(20);
        _store.Saves.Clear();

        await ChangeLimitAsync(30, expectedVersion: 1);

        var ledger = $"{AuditEntry.SettingChanged},{AuditEntry.SettingChanged}";
        Assert.AreEqual($"{ledger}|{TestSettings.Limit.Name}=20", _store.Saves[0], "The ledger row is saved before the value changes.");
        Assert.AreEqual($"{ledger}|{TestSettings.Limit.Name}=30", _store.Saves[^1]);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    public async Task ASettingChangeWithoutAReasonIsRefusedAndNothingIsStoredOrAudited(string? reason)
    {
        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => ChangeLimitAsync(20, reason: reason));

        Assert.AreEqual($"{SettingErrorCodes.ReasonRequired}|{DomainErrorKind.Validation}", $"{refused.Code}|{refused.Kind}");
        AssertNothingStored();
    }

    [TestMethod]
    public async Task AReasonLongerThanItsLimitIsRefusedAndNothingIsStoredOrAudited()
    {
        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => ChangeLimitAsync(20, reason: new string('x', PlatformSettings.ReasonMaxLength + 1)));

        Assert.AreEqual(SettingErrorCodes.ReasonTooLong, refused.Code);
        AssertNothingStored();
    }

    // The audit ledger never deletes a row, so a reason that looks like a secret is refused rather than kept for good.
    [TestMethod]
    public async Task AReasonThatLooksLikeASecretIsRefusedWithoutRepeatingItAndNothingIsStoredOrAudited()
    {
        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => ChangeLimitAsync(20, reason: $"Token {LooksLikeAToken}"));

        Assert.AreEqual(SettingErrorCodes.ReasonHoldsSecret, refused.Code);
        Assert.DoesNotContain(LooksLikeAToken, refused.Message);
        AssertNothingStored();
    }

    [TestMethod]
    [DataRow(AppRoles.Requester)]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.BackupApprover)]
    [DataRow(AppRoles.Viewer)]
    public async Task ANonAdminsReadOrChangeOfASettingIsRefusedAndNothingIsReadStoredOrAudited(string role)
    {
        var settings = FakeSettingStore.Settings(_store, _time, AdminId, role);

        var change = await Assert.ThrowsExactlyAsync<DomainException>(() => settings.ChangeAsync(
            new ChangeSettingCommand<int>(TestSettings.Limit, Guid.NewGuid(), 0, 20, Reason), TestContext.CancellationToken));
        var read = await Assert.ThrowsExactlyAsync<DomainException>(() => settings.GetAsync(TestSettings.Limit, TestContext.CancellationToken));

        Assert.AreEqual($"{AuthErrorCodes.Forbidden}|{AuthErrorCodes.Forbidden}", $"{change.Code}|{read.Code}");
        Assert.AreEqual(0, _store.Touches);
        AssertNothingStored();
    }

    [TestMethod]
    public async Task AChangeIsDemandedThroughTheActionGuardBeforeTheStoreIsTouched()
    {
        var admin = new RequestUser(AdminId, AppRoles.Admin);
        var guard = new RecordingGuard(_store);

        await FakeSettingStore.Settings(_store, _time, admin, guard).ChangeAsync(
            new ChangeSettingCommand<int>(TestSettings.Limit, Guid.NewGuid(), 0, 20, Reason), TestContext.CancellationToken);

        Assert.AreEqual($"{AppAction.ChangePlatformSettings}@0", Assert.ContainsSingle(guard.Demands));
        Assert.ContainsSingle(_store.Audit);
    }

    // DOP-170: a setting change asks a step-up verification for that setting (docs/12).
    [TestMethod]
    public async Task AChangeDemandsAStepUpVerificationForThatSetting()
    {
        var admin = new RequestUser(AdminId, AppRoles.Admin);
        var guard = new RecordingGuard(_store);

        await FakeSettingStore.Settings(_store, _time, admin, guard).ChangeAsync(
            new ChangeSettingCommand<int>(TestSettings.Limit, Guid.NewGuid(), 0, 20, Reason), TestContext.CancellationToken);

        Assert.AreEqual($"setting:{TestSettings.Limit.Name}", Assert.ContainsSingle(guard.StepUps).Value);
    }

    [TestMethod]
    public async Task AChangeWithoutAVerificationForThatSettingIsRefusedAndNothingIsStored()
    {
        var admin = new RequestUser(AdminId, AppRoles.Admin);
        var otherSetting = new StepUpProof(AppAction.ChangePlatformSettings, StepUpSubject.Setting(TestSettings.Flag.Name), _time.GetUtcNow().AddMinutes(-1), ["pwd", "mfa"]);
        var guard = new EntraActionGuard(
            new RoleAuthorizer(admin), admin, new ListedRoles(), new UserSessions(new NoUsers(), new FakeRequestStore(), new SessionEndNotifier(NullLogger<SessionEndNotifier>.Instance), _time),
            new EntraCheckSettings(Application: null), new StepUpCheck(new FakeStepUpEvidence(otherSetting), _time), NullLogger<EntraActionGuard>.Instance);

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => FakeSettingStore.Settings(_store, _time, admin, guard).ChangeAsync(
            new ChangeSettingCommand<int>(TestSettings.Limit, Guid.NewGuid(), 0, 20, Reason), TestContext.CancellationToken));

        Assert.AreEqual(AuthErrorCodes.StepUpRequired, refused.Code);
        AssertNothingStored();
    }

    [TestMethod]
    public async Task WhenTheActionGuardRefusesAChangeNothingIsStoredOrAudited()
    {
        var admin = new RequestUser(AdminId, AppRoles.Admin);
        var guard = new RecordingGuard(_store) { Refuse = true };

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => FakeSettingStore.Settings(_store, _time, admin, guard).ChangeAsync(
            new ChangeSettingCommand<int>(TestSettings.Limit, Guid.NewGuid(), 0, 20, Reason), TestContext.CancellationToken));

        Assert.AreEqual(AuthErrorCodes.AccountRevoked, refused.Code);
        Assert.AreEqual(0, _store.Touches);
        AssertNothingStored();
    }

    [TestMethod]
    [DataRow(TestSettings.CeilingInCode + 1, TestSettings.AboveCeiling)]
    [DataRow(0, TestSettings.BelowOne)]
    public async Task AValueThatBreaksItsSettingsSaveTimeRuleIsRefusedWithThatRulesCodeAndNothingIsStoredOrAudited(int value, string code)
    {
        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => ChangeLimitAsync(value));

        Assert.AreEqual($"{code}|{DomainErrorKind.Validation}", $"{refused.Code}|{refused.Kind}");
        AssertNothingStored();
    }

    [TestMethod]
    public async Task AValueAtItsCeilingIsWritten()
    {
        Assert.AreEqual(SettingWriteOutcome.Written, await ChangeLimitAsync(TestSettings.CeilingInCode));

        Assert.AreEqual(TestSettings.CeilingInCode, (await Admin().GetAsync(TestSettings.Limit, TestContext.CancellationToken)).Value);
    }

    [TestMethod]
    public async Task AnOperationCreatedBeforeAChangeReadsTheValueInForceWhenItWasCreatedAndOneCreatedAfterReadsTheNewValue()
    {
        var store = FakeSettingStore.Store(_store, _time);
        var createdBeforeAnyChange = _time.GetUtcNow();
        _time.Advance(TimeSpan.FromMinutes(1));
        await ChangeLimitAsync(20);
        _time.Advance(TimeSpan.FromMinutes(1));
        var createdBetweenChanges = _time.GetUtcNow();
        _time.Advance(TimeSpan.FromMinutes(1));
        await ChangeLimitAsync(30, expectedVersion: 1);
        _time.Advance(TimeSpan.FromMinutes(1));
        var createdAfterBoth = _time.GetUtcNow();

        int[] read =
        [
            await store.ReadInForceAtAsync(TestSettings.Limit, createdBeforeAnyChange, TestContext.CancellationToken),
            await store.ReadInForceAtAsync(TestSettings.Limit, createdBetweenChanges, TestContext.CancellationToken),
            await store.ReadInForceAtAsync(TestSettings.Limit, createdAfterBoth, TestContext.CancellationToken),
        ];

        Assert.AreEqual("10,20,30", string.Join(",", read));
    }

    [TestMethod]
    public async Task ABooleanSettingDefinedWithOnlyANameAndADefaultIsReadChangedVersionedAndAuditedThroughTheSameStore()
    {
        var before = await Admin().GetAsync(TestSettings.Flag, TestContext.CancellationToken);

        var outcome = await Admin().ChangeAsync(new ChangeSettingCommand<bool>(TestSettings.Flag, Guid.NewGuid(), 0, true, "Turned on for the first deploy."), TestContext.CancellationToken);
        var after = await Admin().GetAsync(TestSettings.Flag, TestContext.CancellationToken);

        Assert.AreEqual(new SettingDto<bool>(false, 0, null), before);
        Assert.AreEqual(SettingWriteOutcome.Written, outcome);
        Assert.AreEqual(new SettingDto<bool>(true, 1, Now), after);
        var entry = Assert.ContainsSingle(_store.Audit);
        var change = FakeSettingStore.ChangeOf(entry);
        Assert.AreEqual(
            $"{AuditEntry.SettingChanged}|{TestSettings.Flag.Name}|False|True",
            $"{entry.Action}|{change.GetProperty("setting").GetString()}|{change.GetProperty("before").GetBoolean()}|{change.GetProperty("after").GetBoolean()}");
    }

    [TestMethod]
    public async Task AChangeMadeFromAnEarlierVersionIsRefusedWithAStableCodeAndChangesNothing()
    {
        await ChangeLimitAsync(20);

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => ChangeLimitAsync(30, expectedVersion: 0));

        Assert.AreEqual($"{SettingErrorCodes.VersionConflict}|{DomainErrorKind.Conflict}", $"{refused.Code}|{refused.Kind}");
        Assert.ContainsSingle(_store.Audit);
        Assert.AreEqual(new SettingDto<int>(20, 1, Now), await Admin().GetAsync(TestSettings.Limit, TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task AChangeFromAVersionNotYetReachedIsRefusedAndChangesNothing()
    {
        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => ChangeLimitAsync(20, expectedVersion: 3));

        Assert.AreEqual(SettingErrorCodes.VersionConflict, refused.Code);
        AssertNothingStored();
    }

    [TestMethod]
    public async Task AChangeRepeatedWithItsCommandKeyIsWrittenAndAuditedOnce()
    {
        var key = Guid.NewGuid();

        var first = await ChangeLimitAsync(20, key: key);
        var second = await ChangeLimitAsync(20, key: key);

        Assert.AreEqual($"{SettingWriteOutcome.Written}|{SettingWriteOutcome.AlreadyWritten}", $"{first}|{second}");
        Assert.ContainsSingle(_store.Audit);
        Assert.ContainsSingle(_store.Versions);
    }

    [TestMethod]
    public async Task AChangeWhoseCommitAnswerWasLostIsWrittenAndAuditedOnce()
    {
        _store.LoseNextCommitAnswer = true;

        var outcome = await ChangeLimitAsync(20);

        Assert.AreEqual(SettingWriteOutcome.AlreadyWritten, outcome);
        Assert.ContainsSingle(_store.Audit);
        Assert.ContainsSingle(_store.Versions);
    }

    [TestMethod]
    public async Task AnotherAdminReusingAChangesCommandKeyIsRefusedAndChangesNothing()
    {
        var key = Guid.NewGuid();
        await ChangeLimitAsync(20, key: key);

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => FakeSettingStore.Settings(_store, _time, AdminId + 1, AppRoles.Admin)
            .ChangeAsync(new ChangeSettingCommand<int>(TestSettings.Limit, key, 1, 30, Reason), TestContext.CancellationToken));

        Assert.AreEqual($"{SettingErrorCodes.CreationKeyInUse}|{DomainErrorKind.Conflict}", $"{refused.Code}|{refused.Kind}");
        Assert.ContainsSingle(_store.Audit);
        Assert.AreEqual(20, (await Admin().GetAsync(TestSettings.Limit, TestContext.CancellationToken)).Value);
    }

    [TestMethod]
    public async Task AChangeOfAnotherSettingReusingACommandKeyIsRefusedAndChangesNothing()
    {
        var key = Guid.NewGuid();
        await ChangeLimitAsync(20, key: key);

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => Admin().ChangeAsync(
            new ChangeSettingCommand<bool>(TestSettings.Flag, key, 0, true, Reason), TestContext.CancellationToken));

        Assert.AreEqual(SettingErrorCodes.CreationKeyInUse, refused.Code);
        Assert.ContainsSingle(_store.Audit);
        Assert.IsFalse((await Admin().GetAsync(TestSettings.Flag, TestContext.CancellationToken)).Value);
    }

    [TestMethod]
    public async Task AChangeWithoutACommandKeyIsRefusedAndNothingIsStoredOrAudited()
    {
        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => ChangeLimitAsync(20, key: Guid.Empty));

        Assert.AreEqual(SettingErrorCodes.CreationKeyRequired, refused.Code);
        AssertNothingStored();
    }

    [TestMethod]
    public async Task AChangeToTheValueInPlaceWritesAndAuditsNothing()
    {
        var outcome = await ChangeLimitAsync(10);

        Assert.AreEqual(SettingWriteOutcome.AlreadyInPlace, outcome);
        AssertNothingStored();
    }

    [TestMethod]
    public async Task AStoredValueThatCannotBeReadIsReportedWithAStableCode()
    {
        _store.Seed(TestSettings.Limit.Name, "\"ten\"", Now);

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => Admin().GetAsync(TestSettings.Limit, TestContext.CancellationToken));

        Assert.AreEqual(SettingErrorCodes.ValueUnreadable, refused.Code);
    }

    [TestMethod]
    public async Task AChangeReplacesAStoredValueThatCannotBeReadAndTheLedgerKeepsTheStoredText()
    {
        _store.Seed(TestSettings.Limit.Name, "\"ten\"", Now);

        await ChangeLimitAsync(20, expectedVersion: 1);

        Assert.AreEqual(20, (await Admin().GetAsync(TestSettings.Limit, TestContext.CancellationToken)).Value);
        var change = FakeSettingStore.ChangeOf(Assert.ContainsSingle(_store.Audit));
        Assert.AreEqual("\"ten\"|20", $"{change.GetProperty("before").GetString()}|{change.GetProperty("after").GetInt32()}");
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("Test.Limit")]
    [DataRow("test limit")]
    [DataRow("test-limit")]
    public void ASettingNameOutsideLowerCaseLettersDigitsDotsAndUnderscoresIsRefusedWhenDefined(string name) =>
        Assert.ThrowsExactly<ArgumentException>(() => new SettingDefinition<bool>(name, defaultValue: false));

    private PlatformSettings Admin() => FakeSettingStore.Settings(_store, _time, AdminId, AppRoles.Admin);

    private Task<SettingWriteOutcome> ChangeLimitAsync(int value, int expectedVersion = 0, string? reason = Reason, Guid? key = null) =>
        Admin().ChangeAsync(new ChangeSettingCommand<int>(TestSettings.Limit, key ?? Guid.NewGuid(), expectedVersion, value, reason), TestContext.CancellationToken);

    private void AssertNothingStored()
    {
        Assert.IsEmpty(_store.Audit);
        Assert.IsEmpty(_store.Versions);
    }

    /// <summary>Records each action demanded and how many times the store had been touched by then; refuses as Entra ID would.</summary>
    private sealed class RecordingGuard(FakeSettingStore store) : IActionGuard
    {
        public List<string> Demands { get; } = [];

        public bool Refuse { get; init; }

        public Task<IReadOnlyList<string>> DemandAsync(AppAction action, CancellationToken cancellationToken)
        {
            Demands.Add($"{action}@{store.Touches}");
            return Refuse
                ? Task.FromException<IReadOnlyList<string>>(new DomainException(AuthErrorCodes.AccountRevoked, DomainErrorKind.Forbidden, "Entra ID no longer assigns the role."))
                : Task.FromResult<IReadOnlyList<string>>([AppRoles.Admin]);
        }

        /// <summary>The step-up subjects demanded; the verification itself is taken as done, StepUpTests check it.</summary>
        public List<StepUpSubject> StepUps { get; } = [];

        public Task<IReadOnlyList<string>> DemandAsync(AppAction action, StepUpSubject stepUp, CancellationToken cancellationToken)
        {
            StepUps.Add(stepUp);
            return DemandAsync(action, cancellationToken);
        }
    }
}
